// Task-suite benchmark. Each task opens its own throwaway window, runs the agent with the real
// safety controller (Esc Esc stops; touching the mouse or keyboard pauses, and a paused task times
// out), auto-approves review prompts (counted), then checks the window's state.
//
//   dotnet run -c Release --project bench/Skywin.Tasks -- --scripted   Skywin's own overhead (perfect oracle model)
//   dotnet run -c Release --project bench/Skywin.Tasks                 your configured model (Settings / settings.json)
//   dotnet run -c Release --project bench/Skywin.Tasks -- --live [--voice]   Gemini Live (typed goal, or the goal spoken by a Windows voice)
//   options: --only <task>   --runs <n>   --settings <path>
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Skywin.Actuation;
using Skywin.Agent;
using Skywin.Core;
using Skywin.Core.Models;
using Skywin.Perception;
using Skywin.Perception.Capture;
using Skywin.Perception.Windows;
using Skywin.Safety;
using Skywin.Tasks;

var argv = args.ToList();
string? Opt(string name) => argv.IndexOf(name) is var i and >= 0 && i + 1 < argv.Count ? argv[i + 1] : null;
var scripted = argv.Contains("--scripted");
var only = Opt("--only");
var runs = int.TryParse(Opt("--runs"), out var r) ? Math.Max(1, r) : 1;
var settings = SkywinSettings.Load(Opt("--settings"));

// Windows for the tasks live on their own STA thread.
var ui = new UiThread();
using var hook = new LowLevelInputHook();
hook.Start();
var log = new JsonlActionLog(Path.Combine(Path.GetTempPath(), "skywin-bench-logs"));
using var safety = new SafetyController(hook, new SendInputReleaser(), log);
var reviews = 0;
safety.ReviewHandler = (req, _) =>
{
    Interlocked.Increment(ref reviews);
    return Task.FromResult(true);
};

// --see "<tool json>" ...: runs tool calls through Skywin's real dispatcher, executor and safety
// layer on the real desktop (no model). Each argument is {"name":..., "input":{...}}.
if (argv.Contains("--see"))
{
    using var observer = new ScreenObserver();
    var executor = new ActionExecutor(observer, safety, new DefaultRiskPolicy(settings), log) { MouseSpeed = MouseSpeed.Fast };
    var dispatcher = new ToolDispatcher(observer, executor, log, new NullAgentHost(), new AppMemory(Path.Combine(Path.GetTempPath(), "skywin-bench-memory")));
    safety.StartSession("see demo");
    var n = 0;
    var steps = argv.SkipWhile(a => a != "--see").Skip(1).ToList();
    if (steps is [var file] && File.Exists(file))
    {
        steps = File.ReadAllLines(file).Where(l => l.Trim().StartsWith('{')).ToList(); // one JSON call per line
    }

    foreach (var json in steps)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var call = new ToolCall((++n).ToString(CultureInfo.InvariantCulture), doc.RootElement.GetProperty("name").GetString()!, doc.RootElement.GetProperty("input").Clone());
        var clock = Stopwatch.StartNew();
        var (result, _) = await dispatcher.DispatchAsync(call, default);
        Console.WriteLine($"> {call.Name} {call.Input.GetRawText()}  [{clock.ElapsedMilliseconds} ms]{(result.IsError ? "  ERROR" : string.Empty)}\n{result.Text}\n");
        await Task.Delay(2500);
    }

    safety.Stop("demo finished");
    ui.Dispose();
    return 0;
}

// --goal <file>: runs one free-form goal (the file's text) on the real desktop with the configured
// model, printing every step. ask_user is answered with --answer (or left unanswered). Reviews are
// approved and printed: use only for goals that send, buy and delete nothing.
if (argv.Contains("--goal"))
{
    var goal = File.ReadAllText(Opt("--goal")!).Trim();
    using var observer = new ScreenObserver();
    // Same pacing as the app (Settings → Action speed).
    var speed = ActionSpeed.For(settings.EffectiveActionSpeed);
    var executor = new ActionExecutor(observer, safety, new DefaultRiskPolicy(settings), log, new ExecutorOptions { PreviewDelay = speed.Preview, AfterActionDelay = speed.After }) { MouseSpeed = speed.Mouse };
    var host = new PrintingHost(Opt("--answer"));
    var runner = new AgentRunner(ProviderFactory.Create(settings), observer, executor, safety, log, host,
        new AppMemory(Path.Combine(Path.GetTempPath(), "skywin-bench-memory")),
        new AgentOptions { MaxTurns = int.TryParse(Opt("--turns"), out var t) ? t : 40, PlanFirst = settings.PlanFirst && !argv.Contains("--no-plan"), CustomInstructions = settings.CustomInstructions });
    var step = 0;
    var clock = Stopwatch.StartNew();
    runner.ToolCompleted += (call, result) =>
    {
        var text = result.Text.ReplaceLineEndings(" ");
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"[{clock.Elapsed.TotalSeconds,6:F1}s] #{++step} {call.Name} {call.Input.GetRawText()}{(result.IsError ? "  ERROR" : string.Empty)}\n          -> {(text.Length > 400 ? text[..400] + "…" : text)}"));
    };
    safety.ReviewHandler = (req, _) =>
    {
        Console.WriteLine($"          [review approved] {req}");
        return Task.FromResult(true);
    };
    safety.StateChanged += (state, reason) =>
    {
        Console.WriteLine($"          [safety] {state}: {reason}");
        if (state == SessionState.Paused)
        {
            // A test run that someone interrupts should end, not sit paused until its time limit.
            _ = Task.Delay(20000).ContinueWith(_ =>
            {
                if (safety.State == SessionState.Paused)
                {
                    safety.Stop("paused for 20 s");
                }
            }, TaskScheduler.Default);
        }
    };
    Skywin.Providers.RateLimit.Waiting = d => Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"          [rate limit] waiting {d.TotalSeconds:F0} s"));
    Console.WriteLine($"Goal: {goal}\nModel: {settings.Provider} / {settings.Model}\n");
    var id = safety.StartSession(goal);
    using var limit = CancellationTokenSource.CreateLinkedTokenSource(safety.SessionToken);
    limit.CancelAfter(TimeSpan.FromMinutes(int.TryParse(Opt("--minutes"), out var m) ? m : 10));
    try
    {
        var outcome = await runner.RunAsync(goal, id, limit.Token);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"\nEnd: {outcome.End} after {outcome.Turns} turns, {outcome.Actions} actions, {outcome.Elapsed.TotalSeconds:F0} s, {outcome.InputTokens + outcome.OutputTokens} tokens\nSummary: {outcome.Summary}"));
    }
#pragma warning disable CA1031 // report, don't crash
    catch (Exception ex)
#pragma warning restore CA1031
    {
        Console.WriteLine($"\nFailed: {ex.GetType().Name}: {ex.Message}");
    }

    safety.Stop("goal finished");
    ui.Dispose();
    return 0;
}

if (argv.Contains("--live"))
{
    var code = await LiveBench.RunAsync(ui, safety, log, settings, only, runs, argv.Contains("--voice"));
    ui.Dispose();
    return code;
}

Console.WriteLine(scripted ? "Mode: scripted oracle (measures Skywin's perception + actuation overhead)" : $"Mode: live model {settings.Provider} / {settings.Model}");
Console.WriteLine("Esc Esc stops. Don't touch the mouse or keyboard while it runs.\n");
Console.WriteLine($"{"task",-15} {"run",3} {"ok",-4} {"turns",5} {"actions",7} {"reviews",7} {"seconds",8} {"tokens",8}  note");

var results = new List<(string Task, bool Ok, double Seconds, int Turns)>();
// Forms must only ever be created on the UI thread: creating one here would install a WinForms
// SynchronizationContext on this thread (which has no message loop) and every await would hang.
foreach (var make in BenchTask.Names.Where(n => only is null || n == only))
{
    for (var run = 1; run <= runs; run++)
    {
        var task = ui.Invoke(() => BenchTask.Create(make));
        ui.Invoke(() => task.Form.Show());
        await Task.Delay(300);
        var hwnd = ui.Invoke(() => task.Form.Handle);
        await WindowControl.FocusAsync(hwnd, default);

        using var observer = new ScreenObserver();
        observer.TargetSelector = () => new WindowInfo(hwnd, ui.Invoke(() => task.Form.Text), "bench", Environment.ProcessId, ScreenCapture.WindowBounds(hwnd));
        var bounds = ScreenCapture.WindowBounds(hwnd);
        var executor = new ActionExecutor(observer, safety, new DefaultRiskPolicy(settings), log, new ExecutorOptions
        {
            // Only the task window may be clicked (it belongs to this process, which is normally refused).
            IsBlockedPoint = (x, y) => WindowList.RootAt(x, y) != hwnd,
        })
        { MouseSpeed = MouseSpeed.Fast };

        IModelProvider provider = scripted ? new OracleProvider(task) : ProviderFactory.Create(settings);
        var runner = new AgentRunner(provider, observer, executor, safety, log, new NullAgentHost(), new AppMemory(Path.Combine(Path.GetTempPath(), "skywin-bench-memory")), new AgentOptions { MaxTurns = 15 });
        var before = reviews;
        var id = safety.StartSession(task.Goal);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(safety.SessionToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(scripted ? 1 : 5));

        string note;
        AgentOutcome? outcome = null;
        try
        {
            outcome = await runner.RunAsync(task.Goal, id, timeout.Token);
            note = outcome.End.ToString();
        }
#pragma warning disable CA1031 // a failed task is a data point, not a crash
        catch (Exception ex)
#pragma warning restore CA1031
        {
            note = "error: " + ex.Message;
        }

        var stoppedByUser = safety.State == SessionState.Stopped;
        safety.Stop("task finished");
        await Task.Delay(200);
        var ok = ui.Invoke(task.Succeeded);
        ui.Invoke(() => task.Form.Close());
        var o = outcome;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{task.Name,-15} {run,3} {(ok ? "yes" : "NO"),-4} {o?.Turns ?? 0,5} {o?.Actions ?? 0,7} {reviews - before,7} {o?.Elapsed.TotalSeconds ?? 0,8:F2} {(o is null ? 0 : o.InputTokens + o.OutputTokens),8}  {note}"));
        results.Add((task.Name, ok, o?.Elapsed.TotalSeconds ?? 0, o?.Turns ?? 0));
        if (stoppedByUser && o?.End == AgentEnd.Stopped)
        {
            Console.WriteLine("Stopped by the kill switch.");
            ui.Dispose();
            return 1;
        }
    }
}

var passed = results.Count(x => x.Ok);
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"\n{passed}/{results.Count} succeeded; median {Median(results.Select(x => x.Seconds)):F2} s per task, {results.Sum(x => x.Seconds) / Math.Max(1, results.Sum(x => x.Turns)):F2} s per turn."));
ui.Dispose();
return passed == results.Count ? 0 : 2;

static double Median(IEnumerable<double> xs)
{
    var s = xs.Order().ToList();
    return s.Count == 0 ? 0 : s.Count % 2 == 1 ? s[s.Count / 2] : (s[(s.Count / 2) - 1] + s[s.Count / 2]) / 2;
}

/// <summary>An STA thread with a WinForms message loop for the task windows.</summary>
internal sealed class UiThread : IDisposable
{
    private readonly Thread _thread;
    private readonly Control _marshal;

    public UiThread()
    {
        Control? marshal = null;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            marshal = new Control();
            _ = marshal.Handle;
            ready.Set();
            Application.Run();
        });
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.IsBackground = true;
        _thread.Start();
        ready.Wait();
        _marshal = marshal!;
    }

    public T Invoke<T>(Func<T> f) => (T)_marshal.Invoke(f)!;

    public void Invoke(Action a) => _marshal.Invoke(a);

    public void Dispose() => _marshal.BeginInvoke(Application.ExitThread);
}

/// <summary>A perfect model: plays the task's oracle plan against the real screen text.</summary>
internal sealed class OracleProvider(BenchTask task) : IModelProvider
{
    public string Name => "oracle";

    public bool SupportsImages => false;

    // The planning call (no tools) gets an empty session: the oracle already knows the steps.
    public IModelSession StartSession(string systemPrompt, IReadOnlyList<ToolSpec> tools) => tools.Count == 0 ? new NoPlanSession() : new Session(task);

    private sealed class NoPlanSession : IModelSession
    {
        public void AddUser(string text, byte[]? imageJpeg = null)
        {
        }

        public void AddToolResults(IReadOnlyList<ToolResult> results, string? followUpText = null)
        {
        }

        public async IAsyncEnumerable<ModelEvent> StreamTurnAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            yield return new TurnEnded(StopKind.EndTurn);
        }
    }

    private sealed class Session(BenchTask task) : IModelSession
    {
        private string _screen = string.Empty;
        private int _turn;

        public void AddUser(string text, byte[]? imageJpeg = null) => _screen = text;

        public void AddToolResults(IReadOnlyList<ToolResult> results, string? followUpText = null)
        {
            if (followUpText is not null)
            {
                // Diffs only carry changes; keep the full first view and append changes.
                _screen += "\n" + followUpText;
            }

            foreach (var r in results)
            {
                _screen += "\n" + r.Text;
            }
        }

        public async IAsyncEnumerable<ModelEvent> StreamTurnAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            var plan = task.Oracle;
            if (_turn < plan.Count)
            {
                foreach (var call in plan[_turn++](_screen))
                {
                    yield return new ToolCallReady(call);
                }
            }

            yield return new TurnEnded(StopKind.ToolUse);
        }
    }
}

internal sealed class PrintingHost(string? answer) : IAgentHost
{
    private readonly System.Text.StringBuilder _text = new();

    public void ShowModelText(string delta)
    {
        _text.Append(delta);
        if (delta.Contains('\n', StringComparison.Ordinal))
        {
            Flush();
        }
    }

    public void Say(string text)
    {
        Flush();
        Console.WriteLine($"          [say] {text}");
    }

    public Task<string?> AskUserAsync(string question, CancellationToken cancellationToken)
    {
        Flush();
        Console.WriteLine($"          [ask_user] {question}  => {answer ?? "(no answer)"}");
        return Task.FromResult(answer);
    }

    public void Annotate(Annotation annotation)
    {
    }

    public void PlanChanged(TaskPlan plan)
    {
        Flush();
        Console.WriteLine("          [plan] " + plan.ForUser().ReplaceLineEndings("\n                 "));
    }

    public void ShowText(ScreenText text)
    {
        Flush();
        Console.WriteLine($"          [card {text.TextColor ?? "default"} on {text.Background ?? "default"}] {text.Text}");
    }

    public void ClearAnnotations()
    {
    }

    private void Flush()
    {
        var t = _text.ToString().Trim();
        _text.Clear();
        if (t.Length > 0)
        {
            Console.WriteLine($"          [model] {t.ReplaceLineEndings(" ")}");
        }
    }
}
