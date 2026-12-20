using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Skywin.Actuation;
using Skywin.Agent;
using Skywin.Core;
using Skywin.Core.Models;
using Skywin.Core.Tools;
using Skywin.Perception;
using Skywin.Perception.Capture;
using Skywin.Perception.Windows;

namespace Skywin.Tests;

/// <summary>A scripted model: each turn is a function of everything the agent has sent so far.</summary>
internal sealed partial class ScriptedProvider(params Func<ScriptedProvider.Transcript, IEnumerable<ModelEvent>>[] turns) : IModelProvider
{
    public sealed class Transcript
    {
        public List<string> UserTexts { get; } = [];

        public List<ToolResult> Results { get; } = [];

        public IReadOnlyList<ToolSpec> Tools { get; set; } = [];

        public string System { get; set; } = string.Empty;

        /// <summary>What the planning call (a session with no tools) answers; null = no plan.</summary>
        public string? PlanReply { get; set; } = "1. Do the task.";

        /// <summary>Messages sent to the planning call.</summary>
        public List<string> PlanRequests { get; } = [];

        /// <summary>System prompt of the planning call.</summary>
        public string PlanSystem { get; set; } = string.Empty;

        /// <summary>Finds an element id in the latest screen text, e.g. Id("button", "Click me").</summary>
        public int Id(string role, string name)
        {
            var re = new Regex($"#(\\d+) {Regex.Escape(role)} \"{Regex.Escape(name)}\"");
            for (var i = UserTexts.Count - 1; i >= 0; i--)
            {
                if (re.Match(UserTexts[i]) is { Success: true } m)
                {
                    return int.Parse(m.Groups[1].Value, global::System.Globalization.CultureInfo.InvariantCulture);
                }
            }

            throw new InvalidOperationException($"{role} \"{name}\" not in transcript");
        }
    }

    public Transcript Log { get; } = new();

    public string Name => "scripted";

    public bool SupportsImages => false;

    public IModelSession StartSession(string systemPrompt, IReadOnlyList<ToolSpec> tools)
    {
        if (tools.Count == 0)
        {
            Log.PlanSystem = systemPrompt;
            return new PlanningSession(this);
        }

        Log.System = systemPrompt;
        Log.Tools = tools;
        return new Session(this);
    }

    public static ToolCallReady Call(string name, object args) =>
        new(new ToolCall("c" + Guid.NewGuid().ToString("N")[..6], name, JsonSerializer.SerializeToElement(args)));

    private sealed class Session(ScriptedProvider owner) : IModelSession
    {
        private int _turn;

        public void AddUser(string text, byte[]? imageJpeg = null) => owner.Log.UserTexts.Add(text);

        public void AddToolResults(IReadOnlyList<ToolResult> results, string? followUpText = null)
        {
            owner.Log.Results.AddRange(results);
            if (followUpText is not null)
            {
                owner.Log.UserTexts.Add(followUpText);
            }
        }

        public async IAsyncEnumerable<ModelEvent> StreamTurnAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            if (_turn >= owner._turns.Length)
            {
                yield return new TextDelta("nothing left to do");
                yield return new TurnEnded(StopKind.EndTurn);
                yield break;
            }

            foreach (var e in owner._turns[_turn++](owner.Log))
            {
                yield return e;
            }

            yield return new TurnEnded(StopKind.ToolUse);
        }
    }

    private sealed class PlanningSession(ScriptedProvider owner) : IModelSession
    {
        public void AddUser(string text, byte[]? imageJpeg = null) => owner.Log.PlanRequests.Add(text);

        public void AddToolResults(IReadOnlyList<ToolResult> results, string? followUpText = null) => throw new InvalidOperationException("the planning call has no tools");

        public async IAsyncEnumerable<ModelEvent> StreamTurnAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            if (owner.Log.PlanReply is { } reply)
            {
                yield return new TextDelta(reply);
            }

            yield return new TurnEnded(StopKind.EndTurn, InputTokens: 10, OutputTokens: 5);
        }
    }

    private readonly Func<Transcript, IEnumerable<ModelEvent>>[] _turns = turns;
}

[Trait("Category", "Desktop")]
[Collection("Desktop")]
public sealed class AgentDesktopTests : IDisposable
{
    private readonly TestWindow _w;
    private readonly ScreenObserver _observer = new();
    private readonly TestGate _gate = new();
    private readonly MemoryLog _log = new();
    private readonly NullAgentHost _host = new();
    private readonly string _memoryDir = Path.Combine(Path.GetTempPath(), "skywin-mem-" + Guid.NewGuid().ToString("N"));

    public AgentDesktopTests(TestWindowFixture f)
    {
        _w = f.Window;
        _observer.TargetSelector = () => new WindowInfo(_w.Handle, "Skywin UIA test", "testhost", Environment.ProcessId, ScreenCapture.WindowBounds(_w.Handle));
        _w.Ui(() =>
        {
            _w.TextBox.Text = "hello";
            _w.CheckBox.Checked = true;
        });
    }

    public void Dispose()
    {
        _observer.Dispose();
        if (Directory.Exists(_memoryDir))
        {
            Directory.Delete(_memoryDir, true);
        }
    }

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private AgentRunner Runner(IModelProvider provider, AgentOptions? options = null)
    {
        var executor = new ActionExecutor(_observer, _gate, new FixedPolicy(RiskLevel.Safe), _log, new ExecutorOptions { IsBlockedPoint = (_, _) => false, SettleMax = TimeSpan.FromMilliseconds(300) });
        return new AgentRunner(provider, _observer, executor, _gate, _log, _host, new AppMemory(_memoryDir), options);
    }

    [Fact]
    public async Task Runs_a_multi_step_task_and_sends_back_changes()
    {
        var model = new ScriptedProvider(
            t => [new TextDelta("Filling the form."), ScriptedProvider.Call(ToolCatalog.SetValue, new { id = t.Id("edit", "Greeting"), text = "from the agent" }), ScriptedProvider.Call(ToolCatalog.Toggle, new { id = t.Id("checkbox", "Remember") })],
            t => [ScriptedProvider.Call(ToolCatalog.Remember, new { note = "Greeting box is the first edit" }), ScriptedProvider.Call(ToolCatalog.Done, new { summary = "Form filled." })]);

        var outcome = await Runner(model).RunAsync("Put 'from the agent' in the greeting and untick Remember", "s1", default).WaitAsync(Limit);

        Assert.Equal(AgentEnd.Done, outcome.End);
        Assert.Equal("Form filled.", outcome.Summary);
        Assert.Equal(2, outcome.Actions);
        Assert.Equal("from the agent", (string)_w.Form.Invoke(() => _w.TextBox.Text));
        Assert.False((bool)_w.Form.Invoke(() => _w.CheckBox.Checked));

        Assert.StartsWith("Task from the user:", model.Log.UserTexts[0], StringComparison.Ordinal);
        Assert.Contains("view=\"full\"", model.Log.UserTexts[0], StringComparison.Ordinal);
        Assert.Contains("view=\"changes\"", model.Log.UserTexts[1], StringComparison.Ordinal);
        Assert.Contains("~ #", model.Log.UserTexts[1], StringComparison.Ordinal);
        Assert.All(model.Log.Results.Take(2), r => Assert.False(r.IsError, r.Text));
        Assert.Equal(["Greeting box is the first edit"], new AppMemory(_memoryDir).Notes("testhost"));
    }

    [Fact]
    public async Task Memory_notes_are_offered_on_the_next_task()
    {
        new AppMemory(_memoryDir).Add("testhost", "Save is ctrl+s");
        var model = new ScriptedProvider(_ => [ScriptedProvider.Call(ToolCatalog.Done, new { summary = "nothing to do" })]);
        await Runner(model).RunAsync("check", "s2", default).WaitAsync(Limit);
        Assert.Contains("- Save is ctrl+s", model.Log.UserTexts[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Teaching_mode_hides_and_refuses_acting_tools_but_annotates()
    {
        var model = new ScriptedProvider(
            t => [ScriptedProvider.Call(ToolCatalog.Invoke, new { id = t.Id("button", "Click me") }), ScriptedProvider.Call(ToolCatalog.Annotate, new { shape = "circle", id = t.Id("button", "Click me"), text = "click here" })],
            _ => [ScriptedProvider.Call(ToolCatalog.Done, new { summary = "shown" })]);
        var before = _w.Clicks;

        var outcome = await Runner(model, new AgentOptions { Teaching = true }).RunAsync("show me how to click", "s3", default).WaitAsync(Limit);

        Assert.Equal(AgentEnd.Done, outcome.End);
        Assert.DoesNotContain(model.Log.Tools, t => ToolCatalog.Acting.Contains(t.Name));
        Assert.Contains("Teaching mode is on", model.Log.System, StringComparison.Ordinal);
        Assert.True(model.Log.Results[0].IsError);
        Assert.Equal(before, _w.Clicks);
        var mark = Assert.Single(_host.Annotations);
        Assert.Equal("click here", mark.Text);
        Assert.True(mark.Width > 0);
    }

    [Fact]
    public async Task Ask_user_answer_and_redirect_reach_the_model()
    {
        _host.Answer = "the blue one";
        AgentRunner? runner = null;
        var model = new ScriptedProvider(
            _ => [ScriptedProvider.Call(ToolCatalog.AskUser, new { question = "Which one?" })],
            _ =>
            {
                runner!.Redirect("actually skip it");
                return [ScriptedProvider.Call(ToolCatalog.ListWindows, new { })];
            },
            _ => [ScriptedProvider.Call(ToolCatalog.Done, new { summary = "skipped", success = false })]);
        runner = Runner(model);

        var outcome = await runner.RunAsync("pick one", "s4", default).WaitAsync(Limit);

        Assert.Equal(AgentEnd.Failed, outcome.End);
        Assert.Equal(["Which one?"], _host.Questions);
        Assert.Contains(model.Log.Results, r => r.Text == "The user answered: the blue one");
        Assert.Contains(model.Log.UserTexts, t => t.Contains("New instruction from the user (takes priority): actually skip it", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancellation_stops_the_task()
    {
        using var cts = new CancellationTokenSource();
        var model = new ScriptedProvider(_ =>
        {
            cts.Cancel();
            return [ScriptedProvider.Call(ToolCatalog.Wait, new { seconds = 5 })];
        });

        var outcome = await Runner(model).RunAsync("wait", "s5", cts.Token).WaitAsync(Limit);
        Assert.Equal(AgentEnd.Stopped, outcome.End);
    }

    [Fact]
    public async Task Wait_until_text_returns_when_it_appears_and_errors_when_it_does_not()
    {
        var model = new ScriptedProvider(
            t =>
            {
                // Simulate a slow app: the text shows up 600 ms after the agent starts waiting.
                _ = Task.Delay(600).ContinueWith(_ => _w.Ui(() => _w.TextBox.Text = "Download complete"), TaskScheduler.Default);
                return [ScriptedProvider.Call(ToolCatalog.Wait, new { until_text = "download COMPLETE", seconds = 5 })];
            },
            _ => [ScriptedProvider.Call(ToolCatalog.Wait, new { until_text = "never shows up", seconds = 0.5 })],
            _ => [ScriptedProvider.Call(ToolCatalog.Done, new { summary = "ok" })]);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await Runner(model).RunAsync("wait for the download", "s7", default).WaitAsync(Limit);

        var found = model.Log.Results[0];
        Assert.False(found.IsError, found.Text);
        Assert.StartsWith("found \"download COMPLETE\" in #", found.Text, StringComparison.Ordinal);
        Assert.Contains("Download complete", found.Text, StringComparison.Ordinal);
        Assert.True(model.Log.Results[1].IsError);
        Assert.Contains("did not appear within 0.5s", model.Log.Results[1].Text, StringComparison.Ordinal);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), "waited for the change, not the full timeout");
    }

    [Fact]
    public async Task Text_only_reply_ends_the_task()
    {
        var model = new ScriptedProvider();
        var outcome = await Runner(model).RunAsync("hello?", "s6", default).WaitAsync(Limit);
        Assert.Equal(AgentEnd.Done, outcome.End);
        Assert.Equal("nothing left to do", outcome.Summary);
    }
}
