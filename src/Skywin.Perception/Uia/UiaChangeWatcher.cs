using System.Collections.Concurrent;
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
    private readonly CUIAutomation8 _uia;
    private readonly Handler _handler;
    private readonly BlockingCollection<Action> _work = [];
    private readonly Thread _thread;
    private readonly Lock _gate = new();
    private IUIAutomationElement? _watched;
    private TaskCompletionSource _changed = NewSignal();
    private long _lastChangeTimestamp = Stopwatch.GetTimestamp();

    /// <summary>Starts listening for focus changes everywhere.</summary>
    public UiaChangeWatcher()
    {
        _handler = new Handler(this);

        // UIA wants event handlers added and removed from one MTA thread that is not a UI thread;
        // removal can block while an event is in flight, so it never runs on a caller's thread.
        _thread = new Thread(() =>
        {
            foreach (var action in _work.GetConsumingEnumerable())
            {
                try
                {
                    action();
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    // A window went away mid-call; nothing to clean up.
                }
            }
        })
        {
            IsBackground = true,
            Name = "Skywin UIA events",
        };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();

        CUIAutomation8? uia = null;
        Run(() =>
        {
            uia = new CUIAutomation8();
            ((IUIAutomation2)uia).TransactionTimeout = 3000;
            ((IUIAutomation2)uia).ConnectionTimeout = 2000;
        });
        _uia = uia!;

        // Windows sometimes refuses an event registration ("Unexpected HRESULT"), e.g. while other
        // UI Automation clients start at the same moment. Events only make settling faster, so
        // retry briefly and otherwise carry on without them: waits fall back to their time limits.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Run(() => _uia.AddFocusChangedEventHandler(null, _handler));
                FocusEvents = true;
                break;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                Thread.Sleep(100 * (attempt + 1));
            }
        }
    }

    /// <summary>False when Windows refused focus-change events; waits then rely on their time limits.</summary>
    public bool FocusEvents { get; private set; }

    /// <summary>Raised on a UIA thread for every change. Keep handlers short.</summary>
    public event Action<UiChangeKind>? Changed;

    /// <summary>How long since the last change.</summary>
    public TimeSpan SinceLastChange => Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastChangeTimestamp));

    /// <summary>Also watch structure and property changes inside one top-level window (replaces the previous one).</summary>
    public void Watch(nint hwnd) => Run(() =>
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
    });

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
        if (_work.IsAddingCompleted)
        {
            return;
        }

        // Bounded: if UIA blocks on removal, give up waiting; the background thread dies with the process.
        Run(
            () =>
            {
                lock (_gate)
                {
                    Unwatch();
                }

                _uia.RemoveAllEventHandlers();
            },
            TimeSpan.FromSeconds(2));
        _work.CompleteAdding();
    }

    private void Run(Action action, TimeSpan? timeout = null)
    {
        using var done = new ManualResetEventSlim();
        Exception? error = null;
        _work.Add(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                error = ex;
            }
            finally
            {
                done.Set();
            }
        });

        if (!done.Wait(timeout ?? TimeSpan.FromSeconds(10)))
        {
            return;
        }

        if (error is System.Runtime.InteropServices.COMException com)
        {
            throw com;
        }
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
