using System.Diagnostics;
using Interop.UIAutomationClient;
using static Skywin.Perception.NativeMethods;

namespace Skywin.Perception.Uia;

/// <summary>Options for <see cref="UiaTreeReader"/>.</summary>
public sealed record ReaderOptions
{
    /// <summary>Ask the provider to skip off-screen elements. Much faster on long lists; a few apps misreport it.</summary>
    public bool SkipOffscreen { get; init; } = true;

    /// <summary>Deepest level copied out of UIA.</summary>
    public int MaxDepth { get; init; } = 64;

    /// <summary>Initial limit for one UI Automation call (<see cref="UiaTreeReader.Timeout"/> can change it later).</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>
    /// Chromium and Electron apps build their accessibility tree only after a UIA client first
    /// asks, so the first read of a window can be nearly empty. When the first read of a window
    /// has fewer elements than this, wait <see cref="WarmUpDelay"/> and read once more.
    /// </summary>
    public int WarmUpBelowElements { get; init; } = 30;

    /// <summary>Wait before the warm-up re-read.</summary>
    public TimeSpan WarmUpDelay { get; init; } = TimeSpan.FromMilliseconds(150);
}

/// <summary>
/// Reads a window's accessibility tree through UI Automation in a single cross-process
/// call (a cache request over the whole subtree), then copies it into <see cref="UiNode"/>s.
/// Call from a background thread, never the UI thread of a window being read.
/// </summary>
public sealed class UiaTreeReader
{
    private readonly CUIAutomation8 _uia = new();
    private readonly IUIAutomationCacheRequest _request;
    private readonly ElementRegistry _registry;
    private readonly ReaderOptions _options;
    private readonly object _notSupported;
    private readonly HashSet<nint> _seen = [];
    private TimeSpan _timeout;
    private Dictionary<int, IUIAutomationElement> _live = [];
    private Dictionary<int, IUIAutomationElement> _building = [];

    /// <summary>Creates a reader that assigns ids through <paramref name="registry"/>.</summary>
    public UiaTreeReader(ElementRegistry registry, ReaderOptions? options = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _options = options ?? new ReaderOptions();

        Timeout = _options.Timeout;
        _notSupported = _uia.ReservedNotSupportedValue;

        _request = _uia.CreateCacheRequest();
        foreach (var id in UiaPropertyIds.Snapshot)
        {
            _request.AddProperty(id);
        }

        _request.TreeScope = TreeScope.TreeScope_Element | TreeScope.TreeScope_Subtree;
        _request.TreeFilter = _options.SkipOffscreen
            ? _uia.CreateAndCondition(_uia.ControlViewCondition, _uia.CreatePropertyCondition(UiaPropertyIds.IsOffscreen, false))
            : _uia.ControlViewCondition;
    }

    /// <summary>
    /// How long one UI Automation call may take before the app counts as not answering
    /// (UIA_E_TIMEOUT). Applies to reads and to actions on elements from this reader.
    /// </summary>
    public TimeSpan Timeout
    {
        get => _timeout;
        set
        {
            _timeout = value;
            var ms = (uint)Math.Clamp(value.TotalMilliseconds, 500, int.MaxValue);
            ((IUIAutomation2)_uia).TransactionTimeout = ms;
            ((IUIAutomation2)_uia).ConnectionTimeout = ms;
        }
    }

    /// <summary>Live UIA element for an id from the most recent snapshot.</summary>
    public bool TryGetElement(int id, out IUIAutomationElement element)
    {
        lock (_seen)
        {
            return _live.TryGetValue(id, out element!);
        }
    }

    /// <summary>The underlying automation object, for watchers that share it.</summary>
    internal CUIAutomation8 Automation => _uia;

    /// <summary>Returns the top-level window that has the user's focus.</summary>
    public static nint ForegroundWindow()
    {
        var hwnd = GetForegroundWindow();
        return hwnd == 0 ? 0 : GetAncestor(hwnd, GA_ROOT);
    }

    /// <summary>Snapshots the foreground window, or null when there is none.</summary>
    public UiSnapshot? ReadForeground()
    {
        var hwnd = ForegroundWindow();
        return hwnd == 0 ? null : ReadWindow(hwnd);
    }

    /// <summary>Snapshots one top-level window (re-reading once on first sight if it looks unbuilt).</summary>
    public UiSnapshot ReadWindow(nint hwnd)
    {
        var snapshot = ReadOnce(hwnd);
        bool firstSight;
        lock (_seen)
        {
            firstSight = _seen.Add(hwnd);
        }

        if (firstSight && snapshot.Count < _options.WarmUpBelowElements)
        {
            Thread.Sleep(_options.WarmUpDelay);
            var again = ReadOnce(hwnd);
            snapshot = again with { Elapsed = snapshot.Elapsed + _options.WarmUpDelay + again.Elapsed };
        }

        return snapshot;
    }

    private UiSnapshot ReadOnce(nint hwnd)
    {
        var sw = Stopwatch.StartNew();
        var element = _uia.ElementFromHandleBuildCache(hwnd, _request);
        _building = [];
        var root = Convert(element, 0);
        sw.Stop();
        lock (_seen)
        {
            _live = _building;
        }

        var pid = AsInt(element.GetCachedPropertyValue(UiaPropertyIds.ProcessId)) ?? 0;
        return new UiSnapshot(root, ProcessName(pid), pid, sw.Elapsed);
    }

    private UiNode Convert(IUIAutomationElement e, int depth)
    {
        // Assign the id before visiting children so parents get lower numbers than their children.
        var id = _registry.IdFor(Get(e, UiaPropertyIds.RuntimeId) as int[]);
        _building[id] = e;

        var children = new List<UiNode>();
        if (depth < _options.MaxDepth)
        {
            var cached = e.GetCachedChildren();
            if (cached is not null)
            {
                for (var i = 0; i < cached.Length; i++)
                {
                    children.Add(Convert(cached.GetElement(i), depth + 1));
                }
            }
        }

        var role = ControlTypes.RoleName(AsInt(Get(e, UiaPropertyIds.ControlType)) ?? 0);
        var state = UiState.None;
        if (AsBool(e, UiaPropertyIds.HasKeyboardFocus))
        {
            state |= UiState.Focused;
        }

        if (Get(e, UiaPropertyIds.IsEnabled) is false)
        {
            state |= UiState.Disabled;
        }

        if (AsBool(e, UiaPropertyIds.IsOffscreen))
        {
            state |= UiState.Offscreen;
        }

        var isPassword = AsBool(e, UiaPropertyIds.IsPassword);
        if (isPassword)
        {
            state |= UiState.Password;
        }

        // Pattern properties return a default value (not "unsupported") when the element lacks
        // the pattern, so read them only when the pattern is actually there.
        if (AsBool(e, UiaPropertyIds.IsSelectionItemPatternAvailable) && AsBool(e, UiaPropertyIds.SelectionItemIsSelected))
        {
            state |= UiState.Selected;
        }

        if (AsBool(e, UiaPropertyIds.IsTogglePatternAvailable))
        {
            state |= AsInt(Get(e, UiaPropertyIds.ToggleState)) switch
            {
                0 => UiState.Unchecked,
                1 => UiState.Checked,
                2 => UiState.Indeterminate,
                _ => UiState.None,
            };
        }

        if (AsBool(e, UiaPropertyIds.IsExpandCollapsePatternAvailable))
        {
            state |= AsInt(Get(e, UiaPropertyIds.ExpandCollapseState)) switch
            {
                0 => UiState.Collapsed,
                1 or 2 => UiState.Expanded,
                _ => UiState.None,
            };
        }

        string? value = null;
        if (AsBool(e, UiaPropertyIds.IsValuePatternAvailable))
        {
            value = isPassword ? null : Get(e, UiaPropertyIds.ValueValue) as string;

            // Read-only is only worth tokens on edit boxes; documents and text are routinely read-only.
            if (role == "edit" && AsBool(e, UiaPropertyIds.ValueIsReadOnly))
            {
                state |= UiState.ReadOnly;
            }
        }

        return new UiNode(
            id,
            role,
            Get(e, UiaPropertyIds.Name) as string ?? string.Empty,
            value,
            Get(e, UiaPropertyIds.AutomationId) as string is { Length: > 0 } aid ? aid : null,
            ToRect(Get(e, UiaPropertyIds.BoundingRectangle)),
            state,
            children);
    }

    private object? Get(IUIAutomationElement e, int propertyId)
    {
        try
        {
            var v = e.GetCachedPropertyValue(propertyId);
            return ReferenceEquals(v, _notSupported) ? null : v;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private bool AsBool(IUIAutomationElement e, int propertyId) => Get(e, propertyId) is true;

    private static int? AsInt(object? v) => v is int i ? i : null;

    private static PixelRect ToRect(object? v) =>
        v is double[] { Length: 4 } r && !double.IsInfinity(r[0])
            ? new PixelRect((int)r[0], (int)r[1], (int)r[2], (int)r[3])
            : default;

    private static string ProcessName(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch (ArgumentException)
        {
            return "unknown";
        }
        catch (InvalidOperationException)
        {
            return "unknown";
        }
    }
}
