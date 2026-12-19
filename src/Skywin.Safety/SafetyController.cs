using Skywin.Core;

namespace Skywin.Safety;

/// <summary>State of the agent session as the safety layer sees it.</summary>
public enum SessionState
{
    /// <summary>No session has started yet.</summary>
    Idle,

    /// <summary>The agent may act.</summary>
    Running,

    /// <summary>The human took over; the agent waits until the user resumes.</summary>
    Paused,

    /// <summary>The session ended (kill switch, stop button, or finished).</summary>
    Stopped,
}

/// <summary>Tunables for <see cref="SafetyController"/>.</summary>
public sealed record SafetyOptions
{
    /// <summary>Two Esc presses within this window stop the session.</summary>
    public TimeSpan DoubleTapWindow { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Human mouse drift up to this many pixels does not pause the agent.</summary>
    public int MouseJitterPx { get; init; } = 4;
}

/// <summary>
/// Owns the session state and enforces safety rules 1 and 2 from CLAUDE.md:
/// Esc pressed twice stops everything, and any human input pauses the agent.
/// Every agent action must call <see cref="CheckpointAsync"/> first.
/// </summary>
public sealed class SafetyController : ISafetyGate, IDisposable
{
    private readonly IInputEventSource _source;
    private readonly IInputReleaser _releaser;
    private readonly IActionLog _log;
    private readonly Lock _gate = new();
    private readonly DoubleTapDetector _doubleTap;
    private readonly TakeoverDetector _takeover;
    private readonly HeldInputTracker _held = new();

    private SessionState _state = SessionState.Idle;
    private string? _sessionId;
    private CancellationTokenSource _cts = new();
    private TaskCompletionSource _resumed = NewSignal();

    /// <summary>Wires the controller to an input source. The caller starts and disposes the source.</summary>
    public SafetyController(IInputEventSource source, IInputReleaser releaser, IActionLog log, SafetyOptions? options = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _releaser = releaser ?? throw new ArgumentNullException(nameof(releaser));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        options ??= new SafetyOptions();
        _doubleTap = new DoubleTapDetector(options.DoubleTapWindow);
        _takeover = new TakeoverDetector(options.MouseJitterPx);
        _source.InputReceived += OnInput;
    }

    /// <summary>Raised after every state change with a human-readable reason. Raised on any thread.</summary>
    public event Action<SessionState, string>? StateChanged;

    /// <summary>Current state.</summary>
    public SessionState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>Id of the current or last session.</summary>
    public string? SessionId
    {
        get
        {
            lock (_gate)
            {
                return _sessionId;
            }
        }
    }

    /// <summary>Cancelled the moment the current session stops. Pass it to every model call and action.</summary>
    public CancellationToken SessionToken
    {
        get
        {
            lock (_gate)
            {
                return _cts.Token;
            }
        }
    }

    /// <summary>Starts a new session. Fails if one is already running or paused.</summary>
    public string StartSession(string goal)
    {
        string id;
        lock (_gate)
        {
            if (_state is SessionState.Running or SessionState.Paused)
            {
                throw new InvalidOperationException("A session is already active.");
            }

            _cts.Dispose();
            _cts = new CancellationTokenSource();
            _resumed = NewSignal();
            _doubleTap.Reset();
            _takeover.Reset();
            _held.TakeAll();
            _sessionId = id = Guid.NewGuid().ToString("N")[..12];
            _state = SessionState.Running;
        }

        _log.Append(ActionKind.Session, "start", goal, id);
        StateChanged?.Invoke(SessionState.Running, "Session started");
        return id;
    }

    /// <summary>Pauses a running session. Returns false if it was not running.</summary>
    public bool Pause(string reason)
    {
        string? id;
        lock (_gate)
        {
            if (_state != SessionState.Running)
            {
                return false;
            }

            _state = SessionState.Paused;
            _resumed = NewSignal();
            id = _sessionId;
        }

        ReleaseHeldInput();
        _log.Append(ActionKind.Safety, "pause", reason, id);
        StateChanged?.Invoke(SessionState.Paused, reason);
        return true;
    }

    /// <summary>Resumes a paused session. Only the user should call this.</summary>
    public bool Resume()
    {
        string? id;
        TaskCompletionSource signal;
        lock (_gate)
        {
            if (_state != SessionState.Paused)
            {
                return false;
            }

            _state = SessionState.Running;
            _takeover.Reset();
            _doubleTap.Reset();
            signal = _resumed;
            id = _sessionId;
        }

        signal.TrySetResult();
        _log.Append(ActionKind.User, "resume", null, id);
        StateChanged?.Invoke(SessionState.Running, "Resumed by user");
        return true;
    }

    /// <summary>Ends the session immediately. Returns false if no session was active.</summary>
    public bool Stop(string reason)
    {
        string? id;
        TaskCompletionSource signal;
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_state is not (SessionState.Running or SessionState.Paused))
            {
                return false;
            }

            _state = SessionState.Stopped;
            signal = _resumed;
            cts = _cts;
            id = _sessionId;
        }

        cts.Cancel();
        signal.TrySetResult();
        ReleaseHeldInput();
        _log.Append(ActionKind.Safety, "stop", reason, id);
        StateChanged?.Invoke(SessionState.Stopped, reason);
        return true;
    }

    /// <summary>
    /// Call before every agent action. Returns at once while running, waits while paused,
    /// and throws <see cref="OperationCanceledException"/> once the session has stopped.
    /// </summary>
    public async Task CheckpointAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            Task wait;
            lock (_gate)
            {
                switch (_state)
                {
                    case SessionState.Running:
                        return;
                    case SessionState.Paused:
                        wait = _resumed.Task;
                        break;
                    default:
                        throw new OperationCanceledException("The session is not active.", _cts.Token);
                }
            }

            await wait.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Shows a review request to the user and returns their answer. Set by the app; while unset,
    /// every review is denied. Must return false on timeout.
    /// </summary>
    public Func<ReviewRequest, CancellationToken, Task<bool>>? ReviewHandler { get; set; }

    /// <inheritdoc />
    public async Task<bool> ReviewAsync(ReviewRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ReviewHandler is not { } handler)
        {
            return false;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, SessionToken);
        bool approved;
        try
        {
            approved = await handler(request, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && State == SessionState.Stopped)
        {
            throw new OperationCanceledException("The session stopped during review.", SessionToken);
        }

        // Reaching the Allow button takes a mouse move, which pauses the session. An explicit
        // approval is the user handing control back, so resume.
        if (approved)
        {
            Resume();
        }

        return approved;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _source.InputReceived -= OnInput;
        Stop("Skywin closed");
        _cts.Dispose();
    }

    internal void OnInput(InputEvent e)
    {
        _held.Observe(e);

        var kill = false;
        var takeover = false;
        lock (_gate)
        {
            if (_state is not (SessionState.Running or SessionState.Paused))
            {
                return;
            }

            if (!e.FromAgent && e.Kind == InputEventKind.KeyDown && e.VirtualKey == VirtualKeys.Escape)
            {
                kill = _doubleTap.Tap(e.TimestampMs);
            }

            // Always feed the detector so it tracks where the agent left the cursor.
            takeover = _takeover.IsTakeover(e) && _state == SessionState.Running;
        }

        if (kill)
        {
            Stop("Esc pressed twice");
        }
        else if (takeover)
        {
            Pause($"You took control ({Describe(e)})");
        }
    }

    private void ReleaseHeldInput()
    {
        var (keys, buttons) = _held.TakeAll();
        if (keys.Count > 0 || buttons.Count > 0)
        {
            _releaser.Release(keys, buttons);
        }
    }

    private static string Describe(in InputEvent e) => e.Kind switch
    {
        InputEventKind.KeyDown => string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"key pressed: 0x{e.VirtualKey:X2}{(e.IsInjected ? ", sent by software" : string.Empty)}"),
        InputEventKind.MouseButtonDown => "mouse clicked",
        InputEventKind.MouseWheel => "mouse wheel",
        _ => "mouse moved",
    };

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
