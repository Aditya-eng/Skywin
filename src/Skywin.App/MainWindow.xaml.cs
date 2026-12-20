using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media;
using Skywin.Actuation;
using Skywin.Agent;
using Skywin.Core;
using Skywin.Core.Models;
using Skywin.Core.Tools;
using Skywin.Overlay;
using Skywin.Perception;
using Skywin.Perception.Capture;
using Skywin.Perception.Uia;
using Skywin.Perception.Windows;
using Skywin.Safety;
using Forms = System.Windows.Forms;

namespace Skywin.App;

/// <summary>Control panel: goal, status, start/pause/stop, model text and the local activity feed.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Window is not IDisposable; voice and tray are disposed in Closed.")]
public partial class MainWindow : Window, IAgentHost
{
    private const int MaxActivityRows = 300;
    private const int SW_SHOWNOACTIVATE = 4;

    private readonly SafetyController _safety;
    private readonly JsonlActionLog _log;
    private readonly ScreenObserver _observer;
    private readonly AppMemory _memory;
    private readonly Forms.NotifyIcon _tray;
    private readonly VoiceInput _voice;
    private ScreenOverlay? _overlay;
    private readonly TextCard _card = new();
    private readonly ControlPill _pill = new();
    private readonly PanelHotkey _panelHotkey = new();
    private readonly DispatcherTimer _liveClock = new() { Interval = TimeSpan.FromSeconds(30) };
    private DateTime _liveStarted;
    private int _liveReminders;

    // Card colours the user asked for ("make the text yellow on black"): kept for later cards until Skywin restarts.
    private string? _cardText;
    private string? _planStatus;
    private readonly Forms.ToolStripMenuItem _recordItem = new("Show overlay in screen recordings");
    private TaskPlan? _shownPlan;
    private readonly System.Text.StringBuilder _liveReply = new();
    private string? _cardBackground;
    private bool _spokenSession;
    private readonly string _settingsPath;
    private SkywinSettings _settings;
    private AgentRunner? _runner;
    private LiveAgent? _live;
    private readonly DispatcherTimer _tuckTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private nint _panelHwnd;
    private bool _tuckedForAgent;
    private SessionState _shownState = SessionState.Idle;

    /// <summary>Creates the panel.</summary>
    public MainWindow(SafetyController safety, JsonlActionLog log, ScreenObserver observer, AppMemory memory, SkywinSettings settings, string settingsPath)
    {
        _settingsPath = settingsPath;
        _safety = safety;
        _log = log;
        _observer = observer;
        _memory = memory;
        _settings = settings;
        InitializeComponent();

        // Slow screen reads are worth knowing about while testing: which app, how long, how many retries.
        _observer.ReadBudget = TimeSpan.FromSeconds(_settings.ScreenReadSeconds);
        _observer.SlowRead += (process, took, failures) =>
        {
            var detail = string.Create(CultureInfo.InvariantCulture, $"{process}: {took.TotalSeconds:F1} s, {failures} failed attempt(s)");
            _log.Append(ActionKind.Session, "slow_read", detail, _safety.SessionId);
            Dispatcher.BeginInvoke(() => AddLine("slow screen read · " + detail));
        };

        _safety.StateChanged += (state, reason) => Dispatcher.BeginInvoke(() => ShowState(state, reason));
        // The approval prompt appears next to the action's target, not in a separate dialog.
        _safety.ReviewHandler = (request, ct) => Dispatcher.Invoke(() =>
            ConfirmPrompt.AskAsync(_overlay, request.Target, request.Summary, "Why you are asked: " + request.Reason, TimeSpan.FromSeconds(_settings.ReviewTimeoutSeconds), ct));
        _log.Appended += r => Dispatcher.BeginInvoke(() => AddActivity(r));

        _tray = CreateTray();
        _voice = new VoiceInput(this);
        _voice.HotkeyPressed += () => OnMic(this, new RoutedEventArgs());
        _panelHotkey.Pressed += OnPanelHotkey;
        _pill.PauseToggled += paused =>
        {
            if (paused)
            {
                _safety.Resume();
            }
            else
            {
                _safety.Pause("Paused from the on-screen bar");
            }
        };
        _pill.StopClicked += () => OnStop(this, new RoutedEventArgs());

        // Free tiers limit requests per minute: say so instead of looking stuck.
        Skywin.Providers.RateLimit.Waiting = d => Dispatcher.BeginInvoke(() =>
            AddLine(string.Create(CultureInfo.InvariantCulture, $"⏳ waiting {d.TotalSeconds:F0} s: the model's rate limit (free tiers allow a few requests a minute)")));
        _liveClock.Tick += (_, _) => OnLiveClock();
        // Get out of the way: minimise when you switch to another window (see TuckIfYouSwitched).
        _tuckTimer.Tick += (_, _) =>
        {
            _tuckTimer.Stop();
            TuckIfYouSwitched();
        };
        Deactivated += (_, _) =>
        {
            if (_settings.AutoMinimize)
            {
                _tuckTimer.Start();
            }
        };
        Activated += (_, _) => _tuckTimer.Stop();

        Loaded += (_, _) =>
        {
            _panelHwnd = new WindowInteropHelper(this).Handle;
            PlaceBottomRight();
            ShowMode();
            ApplyVoiceSetting();

            // Recordings (OBS) may show the overlay; Skywin's own screenshots never do.
            ScreenCapture.HideOwnWindows = OverlayCapture.HideForOwnCapture;
            OverlayCapture.Recordable = _settings.RecordOverlay;
            _overlay = new ScreenOverlay();
            if (!_panelHotkey.Register(this))
            {
                AddLine(PanelHotkey.Keys + " is used by another app; click the tray icon to open Skywin.");
            }

            GoalBox.Focus();
        };
        Closed += (_, _) =>
        {
            _card.Hide();
            _pill.Hide();
            _panelHotkey.Dispose();
            _overlay?.Dispose();
            _voice.Dispose();
            _tray.Dispose();
        };

        // Rule 7: never act unseen. The overlay's banner and screen frame show that Skywin is in
        // control even while the panel is minimised; without an overlay, minimising pauses.
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized)
            {
                _tuckedForAgent = false;
            }
            else if (_safety.State == SessionState.Running && _overlay is null)
            {
                _safety.Pause("Panel minimized: Skywin never acts unseen");
            }
        };
    }

    // ---- IAgentHost ----------------------------------------------------------------------------

    /// <inheritdoc />
    public void ShowModelText(string delta) => Dispatcher.BeginInvoke(() =>
    {
        ModelText.Text += delta;
        ModelScroll.ScrollToEnd();

        // Live mode with spoken replies off: what Gemini says is shown on screen instead, one card per reply.
        if (_live is not null && !_settings.SpeakReplies)
        {
            if (delta == "\n")
            {
                var reply = _liveReply.ToString().Trim();
                _liveReply.Clear();
                if (reply.Length > 0 && _settings.ScreenReplies)
                {
                    ShowCard(new ScreenText(reply));
                }
            }
            else
            {
                _liveReply.Append(delta);
            }
        }
    });

    /// <inheritdoc />
    public void Say(string text) => Dispatcher.BeginInvoke(() =>
    {
        ModelText.Text += (ModelText.Text.Length > 0 ? "\n" : string.Empty) + "🗨 " + text;
        ModelScroll.ScrollToEnd();
        if (_settings.ScreenReplies)
        {
            ShowCard(new ScreenText(text));
        }
        if (_spokenSession && _settings.SpeakReplies)
        {
            _voice.Say(text);
        }
    });

    /// <inheritdoc />
    public async Task<string?> AskUserAsync(string question, CancellationToken cancellationToken)
    {
        var answer = await Dispatcher.Invoke(() => Dialogs.AskAsync(this, question, cancellationToken)).ConfigureAwait(false);

        // Typing the answer pauses the session (human input); answering hands control back.
        if (answer is not null && !cancellationToken.IsCancellationRequested)
        {
            _safety.Resume();
        }

        return answer;
    }

    /// <inheritdoc />
    public void Annotate(Annotation annotation) => Dispatcher.BeginInvoke(() =>
    {
        var shape = annotation.Shape switch
        {
            "circle" => MarkShape.Circle,
            "arrow" => MarkShape.Arrow,
            "label" => MarkShape.Label,
            "highlight" => MarkShape.Highlight,
            "line" => MarkShape.Line,
            "step" => MarkShape.Step,
            _ => MarkShape.Box,
        };
        _overlay?.Annotate(shape, annotation.X, annotation.Y, annotation.Width, annotation.Height, annotation.Text, MarkColors.Named(annotation.Color), annotation.To);
        AddLine($"mark {annotation.Shape}{(annotation.Text is null ? string.Empty : ": " + annotation.Text)}");
    });

    /// <inheritdoc />
    public void ClearAnnotations() => Dispatcher.BeginInvoke(() =>
    {
        _overlay?.Clear();
        _card.Hide();
    });

    /// <inheritdoc />
    public void ShowText(ScreenText text) => Dispatcher.BeginInvoke(() =>
    {
        ModelText.Text += (ModelText.Text.Length > 0 ? "\n" : string.Empty) + "📝 " + text.Text;
        ModelScroll.ScrollToEnd();
        ShowCard(text);
    });

    /// <inheritdoc />
    public void PlanChanged(TaskPlan plan) => Dispatcher.BeginInvoke(() =>
    {
        var fresh = !ReferenceEquals(plan, _shownPlan); // a new plan (or the first), not the next step
        _shownPlan = plan;
        _planStatus = plan.Status();
        AddLine(fresh ? plan.ForUser() : "→ " + plan.Status(200));
        ShowPillState();

        // With Show plan on, the plan sits in the corner while the agent works (plain colours: it
        // isn't an answer); the agent's own cards and the final answer replace it. Off: the plan
        // works in the background and is only listed in the panel.
        if (_settings.ShowPlan && _settings.ScreenReplies && _overlay is not null)
        {
            _card.Show(plan.ForUser(), CardColors.Resolve(null, null), CardPosition.Corner, null);
        }
    });

    /// <summary>Puts a text card on screen, in the colours asked for now or earlier.</summary>
    private void ShowCard(ScreenText text)
    {
        if (_overlay is null)
        {
            return; // no overlay (e.g. a capture-protected session): the panel shows the text
        }

        if (text.TextColor is not null || text.Background is not null)
        {
            _cardText = text.TextColor;
            _cardBackground = text.Background;
        }

        var position = text.Position switch
        {
            "center" => CardPosition.Center,
            "bottom" => CardPosition.Bottom,
            "corner" => CardPosition.Corner,
            _ => CardPosition.Top,
        };
        _card.Show(text.Text, CardColors.Resolve(_cardText, _cardBackground), position, text.Near);
    }

    // ---- Session ---------------------------------------------------------------------------------

    private void OnGoalKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && StartButton.IsEnabled)
        {
            e.Handled = true;
            StartTask(spoken: false);
        }
    }

    private void OnStart(object sender, RoutedEventArgs e) => StartTask(spoken: false);

    private void StartTask(bool spoken)
    {
        var goal = GoalBox.Text.Trim();
        if (goal.Length == 0)
        {
            GoalBox.Focus();
            return;
        }

        _spokenSession = spoken;
        _overlay?.Clear(); // teaching marks stay up after a task until the next one starts
        _card.Hide();

        IModelProvider provider;
        try
        {
            provider = ProviderFactory.Create(_settings);
        }
        catch (InvalidOperationException ex)
        {
            MessageBox.Show(this, ex.Message, "Skywin", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var executor = CreateExecutor();

        var runner = new AgentRunner(provider, _observer, executor, _safety, _log, this, _memory, new AgentOptions { Teaching = _settings.Teaching, CustomInstructions = _settings.CustomInstructions, PlanFirst = _settings.PlanFirst });
        _planStatus = _settings.PlanFirst ? "Planning…" : null;
        _shownPlan = null;
        runner.ToolCompleted += (call, result) => Dispatcher.BeginInvoke(() => OnToolCompleted(call, result));
        runner.InjectionSuspected += excerpt => Dispatcher.BeginInvoke(() =>
            AddLine("⚠ on-screen text tried to instruct the agent (ignored): " + excerpt));
        _runner = runner;

        ModelText.Text = string.Empty;
        var id = _safety.StartSession(goal);
        _ = RunAsync(runner, goal, id, _safety.SessionToken);
    }

    private ActionExecutor CreateExecutor()
    {
        // A flash on each target before acting, so you can see what is about to happen (its length follows the action speed).
        var speed = ActionSpeed.For(_settings.EffectiveActionSpeed);
        var options = new ExecutorOptions
        {
            PreviewDelay = _settings.DryRun ? TimeSpan.FromMilliseconds(1200) : speed.Preview,
            AfterActionDelay = speed.After,
            // A point under the panel: move the panel out of the way instead of failing the action.
            IsBlockedPoint = (x, y) => WindowList.IsOwn(WindowList.RootAt(x, y)) && !TuckForAgent(x, y) && !HideCardForAgent(x, y),
        };
        var executor = new ActionExecutor(_observer, _safety, new DefaultRiskPolicy(_settings), _log, options)
        {
            DryRun = _settings.DryRun,
            MouseSpeed = speed.Mouse,
        };
        executor.Previewing += p => Dispatcher.BeginInvoke(() =>
        {
            if (!p.Target.IsEmpty)
            {
                _overlay?.ShowPreview(p.Target.X, p.Target.Y, p.Target.Width, p.Target.Height, (executor.DryRun ? "would " : string.Empty) + p.Label, TimeSpan.FromMilliseconds(executor.DryRun ? 1800 : 700));
            }

            if (executor.DryRun)
            {
                AddLine("would " + p.Label);
            }
        });

        return executor;
    }

    private void OnLive(object sender, RoutedEventArgs e)
    {
        if (_live is not null)
        {
            _safety.Stop("Live mode off");
            return;
        }

        var key = ProviderFactory.GeminiKey(_settings);
        if (key is null)
        {
            MessageBox.Show(this, "Live mode uses Gemini Live. Add a Gemini API key in Settings (free at aistudio.google.com).", "Skywin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        LiveAudio? audio = null;
        try
        {
            audio = new LiveAudio { Muted = !_settings.SpeakReplies };
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or System.IO.IOException)
        {
            AddLine("No microphone or speakers available; live mode works with the Tell box only. (" + ex.Message + ")");
        }

        _overlay?.Clear();
        _card.Hide();
        var executor = CreateExecutor();
        var live = new LiveAgent(_observer, executor, _log, this, _memory, audio, new LiveOptions
        {
            Model = _settings.LiveModel,
            ApiKey = key,
            Fps = _settings.LiveFps,
            EchoGuard = _settings.LiveEchoGuard,
            Teaching = _settings.Teaching,
            CustomInstructions = _settings.CustomInstructions,
        });
        var heard = new System.Text.StringBuilder();
        live.UserSaid += text => Dispatcher.BeginInvoke(() =>
        {
            // Speaking to Skywin after taking over the mouse hands control back, like the Tell box.
            if (_safety.State == SessionState.Paused)
            {
                _safety.Resume();
            }

            heard.Append(text);
            VoiceText.Visibility = Visibility.Visible;
            VoiceText.Text = "You: " + Short(heard.ToString().Trim(), 200);
        });
        live.Status += status => Dispatcher.BeginInvoke(() => ReasonText.Text = status);
        live.ToolCompleted += (call, result) => Dispatcher.BeginInvoke(() =>
        {
            heard.Clear();
            OnToolCompleted(call, result);
        });
        _liveReply.Clear();
        _live = live;
        _liveStarted = DateTime.UtcNow;
        _liveReminders = 0;
        _liveClock.Start();

        ModelText.Text = string.Empty;
        _spokenSession = false; // the live model speaks for itself
        var id = _safety.StartSession("live mode");
        _ = RunLiveAsync(live, audio, id, _safety.SessionToken);
    }

    private async Task RunLiveAsync(LiveAgent live, LiveAudio? audio, string sessionId, CancellationToken token)
    {
        string reason;
        try
        {
            var outcome = await live.RunAsync(sessionId, token).ConfigureAwait(false);
            reason = string.Create(CultureInfo.InvariantCulture, $"Live mode ended: {outcome.Reason} ({outcome.Actions} actions, {outcome.Elapsed.TotalMinutes:F1} min)");
        }
#pragma warning disable CA1031 // Any failure must still end the session and say why.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            reason = "Live mode error: " + ex.Message;
            _log.Append(ActionKind.Session, "error", ex.GetType().Name + ": " + ex.Message, sessionId);
        }

        audio?.Dispose();
        live.Dispose();
        _live = null;
        await Dispatcher.BeginInvoke(() =>
        {
            _liveClock.Stop();
            MicButton.Content = "🎤 Talk";
        });
        _safety.Stop(reason);
        await Dispatcher.BeginInvoke(() => VoiceText.Visibility = Visibility.Collapsed);
    }

    private async Task RunAsync(AgentRunner runner, string goal, string sessionId, CancellationToken token)
    {
        string reason;
        try
        {
            var outcome = await runner.RunAsync(goal, sessionId, token).ConfigureAwait(false);
            reason = AgentOutcomeText.Describe(outcome);
            if (outcome.End != AgentEnd.Stopped)
            {
                Say(outcome.Summary);
            }
        }
#pragma warning disable CA1031 // Any failure must still end the session and say why; a stuck "Running" state is worse.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            reason = (ex is System.Runtime.InteropServices.COMException ? "Couldn't read the screen: " : "Error: ") + ex.Message;
            _log.Append(ActionKind.Session, "error", ex.GetType().Name + ": " + ex.Message, sessionId);
        }

        _safety.Stop(reason);
        _runner = null;
    }

    private void OnToolCompleted(ToolCall call, ToolResult result)
    {
        // Acting tools are already in the log feed; show the others and every error.
        if (result.IsError || !ToolCatalog.Acting.Contains(call.Name))
        {
            AddLine($"{(result.IsError ? "✗ " : "· ")}{call.Name}: {Short(result.Text)}");
        }
    }

    private void OnRedirectKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OnRedirect(sender, e);
        }
    }

    private void OnRedirect(object sender, RoutedEventArgs e)
    {
        var text = RedirectBox.Text.Trim();
        if (text.Length == 0 || (_runner is null && _live is null))
        {
            return;
        }

        if (_live is { } live)
        {
            _ = live.SendTextAsync(text, _safety.SessionToken);
        }
        else
        {
            _runner!.Redirect(text);
        }

        _log.Append(ActionKind.User, "redirect", text, null);
        RedirectBox.Clear();
        _safety.Resume();
    }

    private async void OnMic(object sender, RoutedEventArgs e)
    {
        if (_live is { } live)
        {
            // Live mode always listens; the mic button (and Ctrl+Alt+Space) mutes it so you can type instead.
            live.MicMuted = !live.MicMuted;
            MicButton.Content = live.MicMuted ? "🎤 Unmute" : "🔇 Mute mic";
            AddLine(live.MicMuted ? "mic muted: type in the box below; press again to talk" : "mic on: Skywin is listening");
            ShowPillState();
            return;
        }

        if (!_settings.Voice)
        {
            return;
        }

        if (_voice.IsListening)
        {
            _voice.Cancel();
            return;
        }

        // Pressing the hotkey during a task is human input, so the task is already paused: the
        // spoken words become a redirect and control goes back to Skywin afterwards.
        var during = _safety.State is SessionState.Running or SessionState.Paused;
        VoiceText.Visibility = Visibility.Visible;
        MicButton.Content = "■ Stop";
        try
        {
            var text = await _voice.ListenAsync(
                _settings,
                status => Dispatcher.BeginInvoke(() => VoiceText.Text = status),
                partial =>
                {
                    if (during)
                    {
                        RedirectBox.Text = partial;
                    }
                    else
                    {
                        GoalBox.Text = partial;
                    }
                });
            if (text is null)
            {
                return;
            }

            if (during && _runner is not null)
            {
                RedirectBox.Text = text;
                OnRedirect(this, new RoutedEventArgs());
            }
            else if (!during)
            {
                GoalBox.Text = text;
                StartTask(spoken: true);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Net.Http.HttpRequestException or System.Runtime.InteropServices.COMException)
        {
            VoiceText.Text = "Voice error: " + ex.Message;
        }
        finally
        {
            MicButton.Content = "🎤 Talk";
        }
    }

    private void ApplyVoiceSetting()
    {
        _voice.UnregisterHotkey();
        MicButton.Visibility = _settings.Voice ? Visibility.Visible : Visibility.Collapsed;
        if (_settings.Voice && !_voice.RegisterHotkey())
        {
            VoiceText.Visibility = Visibility.Visible;
            VoiceText.Text = "Ctrl+Alt+Space is used by another app; use the Talk button.";
        }
    }

    private void OnPauseResume(object sender, RoutedEventArgs e)
    {
        if (_safety.State == SessionState.Paused)
        {
            _safety.Resume();
        }
        else
        {
            _safety.Pause("Paused from panel");
        }
    }

    private void OnStop(object sender, RoutedEventArgs e)
    {
        _voice.StopSpeaking();
        _safety.Stop("Stop button");
    }

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(this, _settings);
        if (dialog.ShowDialog() == true && dialog.Result is { } updated)
        {
            updated.Save(_settingsPath);
            _settings = updated;
            _observer.ReadBudget = TimeSpan.FromSeconds(updated.ScreenReadSeconds);
            OverlayCapture.Recordable = updated.RecordOverlay;
            _recordItem.Checked = updated.RecordOverlay;
            ShowMode();
            ApplyVoiceSetting();
        }
    }

    // ---- UI helpers ------------------------------------------------------------------------------

    private Forms.NotifyIcon CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Show Skywin", null, (_, _) => Dispatcher.Invoke(ShowPanel));
        menu.Items.Add("Stop session", null, (_, _) => _safety.Stop("Stopped from tray"));
        _recordItem.Checked = _settings.RecordOverlay;
        _recordItem.Click += (_, _) => Dispatcher.Invoke(ToggleRecordOverlay);
        menu.Items.Add(_recordItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Dispatcher.Invoke(Close));

        var tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Shield,
            Text = "Skywin (idle)",
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowPanel);
        return tray;
    }

    /// <summary>Tray: show or hide Skywin's overlay in screen recordings, saved like the setting.</summary>
    private void ToggleRecordOverlay()
    {
        _settings = _settings with { RecordOverlay = !_settings.RecordOverlay };
        _settings.Save(_settingsPath);
        OverlayCapture.Recordable = _settings.RecordOverlay;
        _recordItem.Checked = _settings.RecordOverlay;
        ShowMode();
        AddLine(_settings.RecordOverlay
            ? "Screen recordings (OBS, Game Bar) now show Skywin's overlay. Skywin's own screenshots still leave it out."
            : "Skywin's overlay is hidden from screen recordings again.");
    }

    private void ShowPanel()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void PlaceBottomRight()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 16;
        Top = area.Bottom - ActualHeight - 16;
    }

    private void ShowMode()
    {
        var flags = new List<string> { "v" + Version, _settings.Provider == "anthropic" ? _settings.Model + " · " + _settings.Effort : _settings.Model + " @ " + (_settings.BaseUrl ?? "?"), "live: " + _settings.LiveModel };
        if (_settings.DryRun)
        {
            flags.Add("dry run");
        }

        if (_settings.Teaching)
        {
            flags.Add("teaching");
        }

        if (_settings.RecordOverlay)
        {
            flags.Add("overlay in recordings");
        }

        ModeText.Text = string.Join(" · ", flags);
        if (NewerBuild() is { } newer)
        {
            ModeText.Text += $"\n⚠ You are running an old build. Newer: {newer}";
        }
    }

    private static string Version =>
        typeof(MainWindow).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "?";

    /// <summary>
    /// While testing, builds pile up side by side (artifacts/Skywin-0.2.0-win-x64, -0.2.1-...).
    /// Returns the path of a newer one next to this one, so an old build is never tested by mistake.
    /// </summary>
    private static string? NewerBuild()
    {
        try
        {
            var here = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            var mine = typeof(MainWindow).Assembly.GetName().Version;
            if (here.Parent is null || mine is null || !here.Name.StartsWith("Skywin-", StringComparison.Ordinal))
            {
                return null;
            }

            return here.Parent.GetDirectories("Skywin-*-win-*")
                .Select(d => (Dir: d, Ok: System.Version.TryParse(d.Name.Split('-')[1], out var v), V: v))
                .Where(x => x.Ok && x.V! > new Version(mine.Major, mine.Minor, mine.Build) && File.Exists(Path.Combine(x.Dir.FullName, "Skywin.App.exe")))
                .OrderByDescending(x => x.V)
                .Select(x => Path.Combine(x.Dir.FullName, "Skywin.App.exe"))
                .FirstOrDefault();
        }
        catch (IOException)
        {
            return null;
        }
    }

    private void ShowState(SessionState state, string reason)
    {
        var (text, color) = state switch
        {
            SessionState.Running => ("Running: Skywin is in control", Color.FromRgb(0x2E, 0x7D, 0x32)),
            SessionState.Paused => ("Paused: you have control", Color.FromRgb(0xEF, 0x6C, 0x00)),
            SessionState.Stopped => ("Stopped", Color.FromRgb(0xC6, 0x28, 0x28)),
            _ => ("Idle", Color.FromRgb(0x9E, 0x9E, 0x9E)),
        };

        StatusText.Text = text;
        ReasonText.Text = reason;
        StatusDot.Fill = new SolidColorBrush(color);
        Frame.BorderBrush = state is SessionState.Running or SessionState.Paused ? new SolidColorBrush(color) : Brushes.Transparent;

        var active = state is SessionState.Running or SessionState.Paused;
        StartButton.IsEnabled = !active;
        LiveButton.IsEnabled = !active || _live is not null;
        LiveButton.Content = _live is not null && active ? "■ Live" : "● Live";
        MicButton.IsEnabled = true;
        if (_live is not null && active)
        {
            MicButton.Content = _live.MicMuted ? "🎤 Unmute" : "🔇 Mute mic";
            MicButton.Visibility = Visibility.Visible;
        }
        else if (!active)
        {
            MicButton.Visibility = _settings.Voice ? Visibility.Visible : Visibility.Collapsed;
        }
        GoalBox.IsEnabled = !active;
        SettingsButton.IsEnabled = !active;
        RedirectRow.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        PauseButton.IsEnabled = active;
        PauseButton.Content = state == SessionState.Paused ? "Resume" : "Pause";
        StopButton.IsEnabled = active;
        _tray.Text = Short("Skywin: " + text, 63);
        switch (state)
        {
            case SessionState.Running:
                _overlay?.SetBanner(
                    _live is not null ? "Skywin is live · listening and watching the screen · Esc Esc stops"
                    : _settings.Teaching ? "Skywin is showing you · Esc Esc stops"
                    : "Skywin is in control · Esc Esc stops · move the mouse to take over",
                    color);
                _overlay?.SetCursorRing(!_settings.Teaching);
                break;
            case SessionState.Paused:
                _overlay?.SetBanner("Paused · you have control", color);
                _overlay?.SetCursorRing(false);
                break;
            default:
                _overlay?.SetBanner(null, color);
                _overlay?.SetCursorRing(false);
                if (!_settings.Teaching)
                {
                    _overlay?.Clear();
                }

                break;
        }
        // A new session brings the panel back; a pause (you took over) or the agent's own
        // tucking does not. When the agent tucked it, show it again once the session ends.
        if (state == SessionState.Running && _shownState is SessionState.Idle or SessionState.Stopped && WindowState == WindowState.Minimized)
        {
            ShowPanel();
        }
        else if (!active && _tuckedForAgent && WindowState == WindowState.Minimized)
        {
            _tuckedForAgent = false;
            _ = ShowWindow(_panelHwnd, SW_SHOWNOACTIVATE);
        }

        _shownState = state;
        ShowPillState();
    }

    /// <summary>The on-screen bar: up while a session runs or is paused (and the overlay is available).</summary>
    private void ShowPillState()
    {
        var state = _safety.State;
        if (_overlay is null || state is not (SessionState.Running or SessionState.Paused))
        {
            _pill.Hide();
            return;
        }

        var paused = state == SessionState.Paused;
        var status = paused ? "Paused · you have control"
            : _live is { } live ? $"Live · {LiveMinutes()} min{(live.MicMuted ? " · mic muted" : string.Empty)}"
            : (_settings.Teaching ? "Showing you" : "Working") + (_settings.ShowPlan && _runner is not null && _planStatus is not null ? " · " + _planStatus : string.Empty);
        _pill.Show(status, paused, paused ? Color.FromRgb(0xEF, 0x6C, 0x00) : Color.FromRgb(0x2E, 0x7D, 0x32));
    }

    private int LiveMinutes() => (int)(DateTime.UtcNow - _liveStarted).TotalMinutes;

    /// <summary>Live mode keeps listening (and using the model quota) until stopped: remind every 15 minutes.</summary>
    private void OnLiveClock()
    {
        if (_live is null)
        {
            _liveClock.Stop();
            return;
        }

        ShowPillState();
        var minutes = LiveMinutes();
        if (minutes >= (_liveReminders + 1) * LiveReminderMinutes)
        {
            _liveReminders = minutes / LiveReminderMinutes;
            var note = string.Create(CultureInfo.InvariantCulture, $"Live mode has been on for {minutes} minutes. It keeps listening and using your Gemini quota until you press Stop (or Esc twice).");
            AddLine(note);
            ShowCard(new ScreenText(note, "corner"));
        }
    }

    /// <summary>Minutes between live-mode reminders.</summary>
    internal const int LiveReminderMinutes = 15;

    /// <summary>The agent is about to click where Skywin's own text card is: take the card away instead of failing.</summary>
    private bool HideCardForAgent(int x, int y)
    {
        var root = WindowList.RootAt(x, y);
        return Dispatcher.Invoke(() =>
        {
            if (!_card.Owns(root))
            {
                return false;
            }

            _card.Hide();
            AddLine("note closed: it was over what Skywin is clicking");
            return true;
        });
    }

    /// <summary>Ctrl+Alt+Enter: show the panel with the cursor in the right box.</summary>
    private void OnPanelHotkey()
    {
        ShowPanel();
        if (_safety.State is SessionState.Running or SessionState.Paused)
        {
            RedirectBox.Focus();
        }
        else
        {
            GoalBox.Focus();
            GoalBox.SelectAll();
        }
    }

    /// <summary>
    /// Minimises the panel shortly after you switched to another window. Not while Skywin is
    /// acting: its own window switches don't count (a click of yours pauses it first anyway).
    /// </summary>
    private void TuckIfYouSwitched()
    {
        if (!_settings.AutoMinimize || IsActive || WindowState == WindowState.Minimized || _safety.State == SessionState.Running)
        {
            return;
        }

        var foreground = UiaTreeReader.ForegroundWindow();
        if (foreground != 0 && !WindowList.IsOwn(foreground))
        {
            WindowState = WindowState.Minimized;
        }
    }

    /// <summary>
    /// Called from the executor when an action's point is under a Skywin window. Minimises the
    /// panel if it is the one in the way. True when the point is clear afterwards.
    /// </summary>
    private bool TuckForAgent(int x, int y)
    {
        if (!_settings.AutoMinimize || _overlay is null || _panelHwnd == 0 || WindowList.RootAt(x, y) != _panelHwnd)
        {
            return false;
        }

        Dispatcher.Invoke(() =>
        {
            _tuckTimer.Stop();
            WindowState = WindowState.Minimized;
            _tuckedForAgent = true;
            AddLine("panel minimised: it was over what Skywin is clicking (Esc Esc still stops)");
        });
        for (var i = 0; i < 20 && WindowList.RootAt(x, y) == _panelHwnd; i++)
        {
            Thread.Sleep(40);
        }

        return !WindowList.IsOwn(WindowList.RootAt(x, y));
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hwnd, int command);

    private void AddActivity(ActionRecord r) =>
        AddLine(string.Create(CultureInfo.InvariantCulture, $"{r.Kind,-7} {r.Name}{(r.Detail is null ? string.Empty : ": " + r.Detail)}"), r.Timestamp);

    private void AddLine(string text, DateTimeOffset? at = null)
    {
        var line = string.Create(CultureInfo.InvariantCulture, $"{at ?? DateTimeOffset.Now:HH:mm:ss}  {text}");
        Activity.Items.Add(line);
        while (Activity.Items.Count > MaxActivityRows)
        {
            Activity.Items.RemoveAt(0);
        }

        Activity.ScrollIntoView(line);
    }

    private static string Short(string s, int max = 140) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private void OnOpenLogs(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_log.Directory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_log.Directory}\"") { UseShellExecute = true });
    }

    private void OnDeleteLogs(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, "Delete all Skywin activity logs on this PC?", "Skywin", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes)
        {
            var n = _log.DeleteAll();
            Activity.Items.Clear();
            MessageBox.Show(this, $"Deleted {n} log file(s).", "Skywin");
        }
    }

    private void OnForgetNotes(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, "Delete the notes Skywin keeps about apps on this PC?", "Skywin", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes)
        {
            _memory.Clear();
        }
    }
}
