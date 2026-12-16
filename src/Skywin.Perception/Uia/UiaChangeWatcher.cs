using System.Diagnostics;
using Interop.UIAutomationClient;

namespace Skywin.Perception.Uia;

/// <summary>What kind of UI change happened.</summary>
public enum UiChangeKind
{
    Focus,
    Structure,
    Property,
}

/// <summary>
/// Listens to UIA focus, structure and property events so the agent can wait for the UI
/// to react instead of sleeping for a fixed time. Handlers only record the change;
/// they never call back into UIA.
/// </summary>
public sealed class UiaChangeWatcher : IDisposable
{
    private readonly CUIAutomation8 _uia = new();
    private readonly Handler _handler;
    private readonly Lock _gate = new();
    private IUIAutomationElement? _watched;
    private TaskCompletionSource _changed = NewSignal();
    private long _lastChangeTimestamp = Stopwatch.GetTimestamp();

    /// <summary>Starts listening for focus changes everywhere.</summary>
    public UiaChangeWatcher()
    {
        _handler = new Handler(this);
        _uia.AddFocusChangedEventHandler(null, _handler);
    }

    /// <summary>Raised on a UIA thread for every change. Keep handlers short.</summary>
    public event Action<UiChangeKind>? Changed;

    /// <summary>How long since the last change.</summary>
    public TimeSpan SinceLastChange => Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastChangeTimestamp));

    /// <summary>Also watch structure and property changes inside one top-level window (replaces the previous one).</summary>
    public void Watch(nint hwnd)
    {
        lock (_gate)
        {
            Unwatch();
            _watched = _uia.ElementFromHandle(hwnd);
            _uia.AddStructureChangedEventHandler(_watched, TreeScope.TreeScope_Subtree, null, _handler);
            _uia.AddPropertyChangedEventHandlerNativeArray(
                _watched,
                TreeScope.TreeScope_Subtree,
                null,
                _handler,
                ref UiaPropertyIds.Watched[0],
                UiaPropertyIds.Watched.Length);
        }
    }

    /// <summary>Completes with true on the next change, or false after <paramref name="timeout"/>.</summary>
    public async Task<bool> WaitForChangeAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        Task signal;
        lock (_gate)
        {
            signal = _changed.Task;
        }

        try
        {
            await signal.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    /// <summary>
    /// Waits until the UI has been quiet for <paramref name="quiet"/>, or <paramref name="max"/> passes.
    /// Returns true if it settled.
    /// </summary>
    public async Task<bool> WaitForQuietAsync(TimeSpan quiet, TimeSpan max, CancellationToken cancellationToken = default)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(max.TotalSeconds * Stopwatch.Frequency);
        while (true)
        {
            var since = SinceLastChange;
            if (since >= quiet)
            {
                return true;
            }

            var left = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), deadline);
            if (left <= TimeSpan.Zero)
            {
                return false;
            }

            var step = quiet - since;
            await Task.Delay(step < left ? step : left, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            Unwatch();
        }

        _uia.RemoveAllEventHandlers();
    }

    private void Unwatch()
    {
        if (_watched is null)
        {
            return;
        }

        try
        {
            _uia.RemoveStructureChangedEventHandler(_watched, _handler);
            _uia.RemovePropertyChangedEventHandler(_watched, _handler);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // The window is gone; its handlers went with it.
        }

        _watched = null;
    }

    private void OnChange(UiChangeKind kind)
    {
        Interlocked.Exchange(ref _lastChangeTimestamp, Stopwatch.GetTimestamp());
        TaskCompletionSource fired;
        lock (_gate)
        {
            fired = _changed;
            _changed = NewSignal();
        }

        fired.TrySetResult();
        Changed?.Invoke(kind);
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Handler(UiaChangeWatcher owner) :
        IUIAutomationFocusChangedEventHandler,
        IUIAutomationStructureChangedEventHandler,
        IUIAutomationPropertyChangedEventHandler
    {
        public void HandleFocusChangedEvent(IUIAutomationElement sender) => owner.OnChange(UiChangeKind.Focus);

        public void HandleStructureChangedEvent(IUIAutomationElement sender, StructureChangeType changeType, int[] runtimeId) =>
            owner.OnChange(UiChangeKind.Structure);

        public void HandlePropertyChangedEvent(IUIAutomationElement sender, int propertyId, object newValue) =>
            owner.OnChange(UiChangeKind.Property);
    }
}
