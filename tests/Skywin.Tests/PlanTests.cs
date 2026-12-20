using System.Text.Json;
using Skywin.Actuation;
using Skywin.Agent;
using Skywin.Core;
using Skywin.Core.Models;
using Skywin.Core.Tools;
using Skywin.Perception;

namespace Skywin.Tests;

public class TaskPlanTests
{
    private static readonly string[] StepsWithBlank = ["a", " ", "b"];

    [Fact]
    public void Parses_numbered_steps_and_ignores_the_preamble()
    {
        var plan = TaskPlan.Parse("Here is the plan:\n1. Launch brave with https://www.youtube.com/@mkbhd/videos\n2) Click the first video\n**3.** Click \"...more\", then \"Show transcript\"\nStep 4: count_text \"tech\" within \"Transcript\"\n");

        Assert.NotNull(plan);
        Assert.Equal(4, plan.Steps.Count);
        Assert.Equal("Launch brave with https://www.youtube.com/@mkbhd/videos", plan.Steps[0]);
        Assert.Equal("Click \"...more\", then \"Show transcript\"", plan.Steps[2]);
        Assert.Equal("count_text \"tech\" within \"Transcript\"", plan.Steps[3]);
        Assert.Equal(1, plan.Current);
    }

    [Fact]
    public void Parses_bullets_when_there_are_no_numbers_and_rejects_plain_text()
    {
        Assert.Equal(["Open Notepad", "Type hello", "Save"], TaskPlan.Parse("- Open Notepad\n• Type hello\n* Save")!.Steps);
        Assert.Null(TaskPlan.Parse("I will open Notepad and type hello."));
        Assert.Null(TaskPlan.Parse("   "));
    }

    [Fact]
    public void Caps_steps_and_their_length()
    {
        var text = string.Join('\n', Enumerable.Range(1, 15).Select(i => $"{i}. step {i} " + new string('x', 300)));
        var plan = TaskPlan.Parse(text)!;
        Assert.Equal(TaskPlan.MaxSteps, plan.Steps.Count);
        Assert.All(plan.Steps, s => Assert.True(s.Length <= TaskPlan.MaxStepChars));
    }

    [Fact]
    public void Marks_done_and_current_steps_and_clamps_moves()
    {
        var plan = new TaskPlan(["Open the page", "Click the video", "Count the word"]);
        plan.MoveTo(2);

        var described = plan.Describe();
        Assert.Contains("✓ 1. Open the page", described, StringComparison.Ordinal);
        Assert.Contains("→ 2. Click the video", described, StringComparison.Ordinal);
        Assert.Contains("  3. Count the word", described, StringComparison.Ordinal);
        Assert.StartsWith("Plan\n", plan.ForUser(), StringComparison.Ordinal);
        Assert.Contains("▶ 2. Click the video", plan.ForUser(), StringComparison.Ordinal);
        Assert.Equal("Step 2/3 · Click the video", plan.Status());

        plan.MoveTo(9);
        Assert.Equal(3, plan.Current);
        plan.MoveTo(-1);
        Assert.Equal(1, plan.Current);
        Assert.Equal(20, new TaskPlan([new string('a', 100)]).Status(20).Length);
    }

    [Fact]
    public void Reads_steps_from_an_array_or_a_string()
    {
        Assert.Equal(["a", "b"], TaskPlan.StepsFrom(JsonSerializer.SerializeToElement(StepsWithBlank)));
        Assert.Equal(["first", "second"], TaskPlan.StepsFrom(JsonSerializer.SerializeToElement("1. first\n2. second")));
        Assert.Equal(["just do it"], TaskPlan.StepsFrom(JsonSerializer.SerializeToElement("just do it")));
        Assert.Null(TaskPlan.StepsFrom(JsonSerializer.SerializeToElement(Array.Empty<string>())));
        Assert.Null(TaskPlan.StepsFrom(JsonSerializer.SerializeToElement(3)));
    }

    [Fact]
    public async Task Planner_makes_one_tool_free_call_with_the_task_and_desktop()
    {
        var model = new ScriptedProvider();
        model.Log.PlanReply = "1. Launch brave with https://www.youtube.com/@mkbhd/videos\n2. Click the first video";

        var (plan, inTok, outTok) = await TaskPlanner.MakeAsync(model, "latest MKHD video in Brave", "<desktop>\n</desktop>\n", "use Brave", teaching: false, default);

        Assert.NotNull(plan);
        Assert.Equal(2, plan.Steps.Count);
        Assert.Equal((10, 5), (inTok, outTok));
        var request = Assert.Single(model.Log.PlanRequests);
        Assert.StartsWith("Task from the user: latest MKHD video in Brave\n<desktop>", request, StringComparison.Ordinal);
        Assert.Contains("Known routes", model.Log.PlanSystem, StringComparison.Ordinal);
        Assert.Contains("@<handle>/videos", model.Log.PlanSystem, StringComparison.Ordinal);
        Assert.Contains("Show transcript", model.Log.PlanSystem, StringComparison.Ordinal);
        Assert.Contains("<preferences>\nuse Brave", model.Log.PlanSystem, StringComparison.Ordinal);
        Assert.Empty(model.Log.Tools); // the step-mode session was never started
    }

    [Fact]
    public void Plan_tool_is_offered_in_step_and_teaching_mode_only()
    {
        var spec = Assert.Single(ToolCatalog.All, t => t.Name == ToolCatalog.Plan);
        Assert.Equal("array", spec.InputSchema.GetProperty("properties").GetProperty("steps").GetProperty("type").GetString());
        Assert.Contains(ToolCatalog.Plan, ToolCatalog.TeachingSafe);
        Assert.DoesNotContain(ToolCatalog.Plan, ToolCatalog.Acting);
        Assert.DoesNotContain(LiveAgent.LiveTools(teaching: false), t => t.Name == ToolCatalog.Plan);
        Assert.DoesNotContain(McpServer.DefaultTools(), t => t.Name == ToolCatalog.Plan);
    }
}

public class LinkCheckTests
{
    [Theory]
    [InlineData("https://youtube.com/watch?v=8XmxKPJDGU0", "8XmxKPJDGU0")]
    [InlineData("youtube.com/watch?v=R9K46w1EFWg&t=10", "R9K46w1EFWg")]
    [InlineData("brave https://www.youtube.com/watch?v=F184j09D270", "F184j09D270")]
    [InlineData("https://www.amazon.in/dp/B08N5WRWNW", "B08N5WRWNW")]
    [InlineData("https://mail.google.com/mail/u/0/#inbox/FMfcgzQXJWDsKm9", "FMfcgzQXJWDsKm9")]
    public void Flags_ids_that_never_appeared(string address, string id) =>
        Assert.Equal(id, LinkCheck.UnseenId(address, "Task from the user: open the latest MKHD video\n#12 link \"Some video\""));

    [Theory]
    [InlineData("https://www.youtube.com/@mkbhd/videos")]
    [InlineData("youtube.com")]
    [InlineData("https://www.youtube.com/results?search_query=iphone17pro+review")]
    [InlineData("https://www.google.com/search?q=rtx5090+price")]
    [InlineData("https://www.theverge.com/2026/12/20/iphone-17-review")]
    [InlineData("https://mail.google.com/mail/u/0/#inbox")]
    [InlineData("notepad")]
    [InlineData("ms-settings:display")]
    [InlineData(@"C:\Users\sam\Documents\report2024abc.txt")]
    [InlineData(null)]
    public void Allows_sites_searches_slugs_and_non_web_targets(string? address) =>
        Assert.Null(LinkCheck.UnseenId(address, "nothing relevant"));

    [Fact]
    public void Allows_ids_seen_on_screen_or_in_results()
    {
        var seen = "#19 edit \"Address and search bar\" value \"youtube.com/watch?v=8XmxKPJDGU0\"";
        Assert.Null(LinkCheck.UnseenId("https://www.youtube.com/watch?v=8XmxKPJDGU0", seen));
        Assert.StartsWith("Not opened: \"Zz9", LinkCheck.Refusal("Zz9abc12"), StringComparison.Ordinal);
    }
}

/// <summary>The plan in the step-mode loop. No window is targeted and nothing acts: plan, refused links and failing focus calls only.</summary>
public sealed class PlanRunnerTests : IDisposable
{
    private readonly ScreenObserver _observer = new() { TargetSelector = () => null };
    private readonly MemoryLog _log = new();
    private readonly NullAgentHost _host = new();
    private readonly string _memoryDir = Path.Combine(Path.GetTempPath(), "skywin-mem-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        _observer.Dispose();
        if (Directory.Exists(_memoryDir))
        {
            Directory.Delete(_memoryDir, true);
        }
    }

    private AgentRunner Runner(IModelProvider provider, AgentOptions? options = null)
    {
        var gate = new TestGate();
        var executor = new ActionExecutor(_observer, gate, new FixedPolicy(RiskLevel.Safe), _log, new ExecutorOptions { IsBlockedPoint = (_, _) => false, SettleMax = TimeSpan.FromMilliseconds(100) }) { DryRun = true };
        return new AgentRunner(provider, _observer, executor, gate, _log, _host, new AppMemory(_memoryDir), options);
    }

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private static readonly string[] NewSteps = ["Search YouTube for MKBHD", "Open his channel"];

    [Fact]
    public async Task Plans_before_acting_and_gives_the_plan_to_the_model_and_the_user()
    {
        var model = new ScriptedProvider(_ => [ScriptedProvider.Call(ToolCatalog.Done, new { summary = "ok" })]);
        model.Log.PlanReply = "1. Launch brave with https://www.youtube.com/@mkbhd/videos\n2. Click the first video\n3. Count tech in the transcript";

        var outcome = await Runner(model).RunAsync("Open the latest MKHD video in Brave and count tech", "p1", default).WaitAsync(Limit);

        Assert.Equal(AgentEnd.Done, outcome.End);
        Assert.Single(model.Log.PlanRequests);
        var first = model.Log.UserTexts[0];
        Assert.StartsWith("Task from the user:", first, StringComparison.Ordinal);
        Assert.Contains("<plan>\n→ 1. Launch brave with https://www.youtube.com/@mkbhd/videos\n  2. Click the first video", first, StringComparison.Ordinal);
        Assert.Contains("Follow your plan", model.Log.System, StringComparison.Ordinal);
        Assert.Equal(["Step 1/3 · Launch brave with https://www.youtube.com/@mkbhd/videos"], _host.Plans);
        Assert.Contains(_log.Entries, e => e.Name == "plan" && e.Detail!.StartsWith("1. Launch brave", StringComparison.Ordinal));
        Assert.Equal(15, outcome.InputTokens + outcome.OutputTokens); // the planning call is counted
    }

    [Fact]
    public async Task Plan_tool_moves_to_a_step_or_replaces_the_plan_and_every_turn_repeats_it()
    {
        var model = new ScriptedProvider(
            _ => [ScriptedProvider.Call(ToolCatalog.Plan, new { step = 2 })],
            _ => [ScriptedProvider.Call(ToolCatalog.Plan, new { step = 1, steps = NewSteps })],
            _ => [ScriptedProvider.Call(ToolCatalog.Done, new { summary = "ok" })]);
        model.Log.PlanReply = "1. Open the page\n2. Click the video\n3. Count";

        await Runner(model).RunAsync("count tech", "p2", default).WaitAsync(Limit);

        Assert.Equal("On step 2 of 3: Click the video. Next: Count", model.Log.Results[0].Text);
        Assert.Contains("[Plan] You are on step 2 of 3: Click the video (next: Count)", model.Log.UserTexts[1], StringComparison.Ordinal);
        Assert.StartsWith("On step 1 of 2: Search YouTube for MKBHD.", model.Log.Results[1].Text, StringComparison.Ordinal);
        Assert.Contains("[Plan] You are on step 1 of 2: Search YouTube for MKBHD", model.Log.UserTexts[2], StringComparison.Ordinal);
        Assert.Equal(["Step 1/3 · Open the page", "Step 2/3 · Click the video", "Step 1/2 · Search YouTube for MKBHD"], _host.Plans);
        Assert.Contains(_log.Entries, e => e.Name == "plan" && e.Detail!.StartsWith("new plan: 1. Search YouTube", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Marking_the_same_step_again_does_not_reset_the_stuck_count()
    {
        var model = new ScriptedProvider(
            _ => [.. Focus(3), ScriptedProvider.Call(ToolCatalog.Plan, new { step = 1 })],
            _ => [.. Focus(3), ScriptedProvider.Call(ToolCatalog.Plan, new { step = 1 })],
            _ => [ScriptedProvider.Call(ToolCatalog.Done, new { summary = "ok" })]);
        model.Log.PlanReply = "1. Open the page\n2. Count";

        await Runner(model).RunAsync("count", "p7", default).WaitAsync(Limit);

        Assert.StartsWith("Still on step 1: Open the page. Call plan only when you move", model.Log.Results[3].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("[Skywin]", model.Log.UserTexts[1], StringComparison.Ordinal);
        Assert.Contains("[Skywin] 6 actions since this step started", model.Log.UserTexts[2], StringComparison.Ordinal);
        Assert.Single(_host.Plans); // only the plan itself, no repeats
    }

    [Fact]
    public async Task Numbered_steps_sent_to_the_tool_lose_their_numbers()
    {
        var model = new ScriptedProvider(
            _ => [ScriptedProvider.Call(ToolCatalog.Plan, new { step = 1, steps = NumberedSteps })],
            _ => [ScriptedProvider.Call(ToolCatalog.Done, new { summary = "ok" })]);

        await Runner(model).RunAsync("anything", "p8", default).WaitAsync(Limit);

        Assert.Equal("On step 1 of 2: Focus back on the YouTube tab. Next: Click the Show transcript button.", model.Log.Results[0].Text);
    }

    private static readonly string[] NumberedSteps = ["1. Focus back on the YouTube tab.", "2. Click the Show transcript button."];

    private static ModelEvent[] Focus(int times) =>
        [.. Enumerable.Range(0, times).Select(_ => (ModelEvent)ScriptedProvider.Call(ToolCatalog.FocusWindow, new { query = "no window has this title 7f3a" }))];

    [Fact]
    public async Task Without_a_plan_the_tool_asks_for_steps_first()
    {
        var model = new ScriptedProvider(
            _ => [ScriptedProvider.Call(ToolCatalog.Plan, new { step = 2 })],
            _ => [ScriptedProvider.Call(ToolCatalog.Plan, new { step = 1, steps = "1. Open Notepad\n2. Type hello" })],
            _ => [ScriptedProvider.Call(ToolCatalog.Done, new { summary = "ok" })]);
        model.Log.PlanReply = "I'll just do it.";

        await Runner(model).RunAsync("type hello in notepad", "p3", default).WaitAsync(Limit);

        Assert.DoesNotContain("<plan>", model.Log.UserTexts[0], StringComparison.Ordinal);
        Assert.True(model.Log.Results[0].IsError);
        Assert.Contains("no plan yet", model.Log.Results[0].Text, StringComparison.Ordinal);
        Assert.StartsWith("On step 1 of 2: Open Notepad.", model.Log.Results[1].Text, StringComparison.Ordinal);
        Assert.Contains(_log.Entries, e => e.Name == "plan" && e.Detail!.StartsWith("no steps", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Many_actions_on_one_step_bring_a_nudge_to_re_plan()
    {
        var stuck = Enumerable.Range(0, AgentRunner.StuckAfter).Select(_ => (ModelEvent)ScriptedProvider.Call(ToolCatalog.FocusWindow, new { query = "no window has this title 7f3a" })).ToArray();
        var model = new ScriptedProvider(
            _ => stuck,
            _ => [ScriptedProvider.Call(ToolCatalog.Done, new { summary = "gave up", success = false })]);

        await Runner(model).RunAsync("do something", "p4", default).WaitAsync(Limit);

        Assert.Contains($"[Skywin] {AgentRunner.StuckAfter} actions since this step started", model.Log.UserTexts[1], StringComparison.Ordinal);
        Assert.Contains(_log.Entries, e => e.Name == "plan_nudge");
    }

    [Fact]
    public async Task Made_up_video_links_are_refused_before_anything_opens()
    {
        var model = new ScriptedProvider(
            _ => [ScriptedProvider.Call(ToolCatalog.Launch, new { app = "brave", url = "https://youtube.com/watch?v=8XmxKPJDGU0" })],
            _ => [ScriptedProvider.Call(ToolCatalog.Done, new { summary = "ok" })]);

        await Runner(model).RunAsync("open the latest MKHD video in Brave", "p5", default).WaitAsync(Limit);

        var refused = model.Log.Results[0];
        Assert.True(refused.IsError);
        Assert.StartsWith("Not opened: \"8XmxKPJDGU0\"", refused.Text, StringComparison.Ordinal);
        Assert.Contains(_log.Entries, e => e.Name == "made_up_link");
        Assert.DoesNotContain(_log.Entries, e => e.Kind == ActionKind.Tool && e.Name == ToolCatalog.Launch);
    }

    [Fact]
    public async Task Planning_can_be_turned_off()
    {
        var model = new ScriptedProvider(_ => [ScriptedProvider.Call(ToolCatalog.Done, new { summary = "ok" })]);

        await Runner(model, new AgentOptions { PlanFirst = false }).RunAsync("anything", "p6", default).WaitAsync(Limit);

        Assert.Empty(model.Log.PlanRequests);
        Assert.Empty(_host.Plans);
        Assert.DoesNotContain("<plan>", model.Log.UserTexts[0], StringComparison.Ordinal);
    }
}
