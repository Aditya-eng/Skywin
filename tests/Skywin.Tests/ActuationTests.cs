using System.Text.Json;
using Skywin.Actuation;
using Skywin.Core;
using Skywin.Core.Models;
using Skywin.Core.Tools;
using Skywin.Perception;
using Skywin.Perception.Capture;
using Skywin.Perception.Windows;

namespace Skywin.Tests;

public class ElevationTests
{
    [Fact]
    public void Own_and_null_windows_are_not_above_us()
    {
        Assert.False(Elevation.IsAboveUs(0));
        using var f = new System.Windows.Forms.Form();
        Assert.False(Elevation.IsAboveUs(f.Handle));
    }
}

public class KeyNamesTests
{
    [Theory]
    [InlineData("ctrl+s", new[] { 0x11, 0x53 })]
    [InlineData("Ctrl + Shift + T", new[] { 0x11, 0x10, 0x54 })]
    [InlineData("s+ctrl", new[] { 0x11, 0x53 })]
    [InlineData("enter", new[] { 0x0D })]
    [InlineData("alt+f4", new[] { 0x12, 0x73 })]
    [InlineData("f12", new[] { 0x7B })]
    [InlineData("pagedown", new[] { 0x22 })]
    [InlineData("ctrl++", new[] { 0x11, 0xBB })]
    public void Parses_chords(string chord, int[] expected) => Assert.Equal(expected, KeyNames.Parse(chord));

    [Theory]
    [InlineData("ctrl+banana")]
    [InlineData("a+b")]
    [InlineData("f25")]
    public void Rejects_bad_chords(string chord) => Assert.Throws<FormatException>(() => KeyNames.Parse(chord));
}

public class ToolArgsTests
{
    private static ToolArgs A(string json) => new(JsonDocument.Parse(json).RootElement);

    [Fact]
    public void Reads_typed_values_and_tolerates_common_model_quirks()
    {
        var a = A("""{"id": 12.0, "alt": "#7", "text": "hi", "submit": true, "none": null}""");
        Assert.Equal(12, a.Number("id"));
        Assert.Equal(7, a.OptionalInt("alt"));
        Assert.Equal("hi", a.Text("text"));
        Assert.True(a.Bool("submit"));
        Assert.Null(a.OptionalString("none"));
        Assert.False(a.Has("none"));
    }

    [Fact]
    public void Rejects_wrong_types_missing_values_and_invalid_json_marker()
    {
        Assert.Throws<ToolArgumentException>(() => A("""{"id": "abc"}""").OptionalInt("id"));
        Assert.Throws<ToolArgumentException>(() => A("""{"id": 1.5}""").OptionalInt("id"));
        Assert.Throws<ToolArgumentException>(() => A("{}").Text("text"));
        Assert.Throws<ToolArgumentException>(() => A("""{"text": 5}""").Text("text"));
        Assert.Throws<ToolArgumentException>(() => A("""{"__invalid_json": "{\"id\": 1"}"""));
        Assert.Throws<ToolArgumentException>(() => new ToolArgs(JsonDocument.Parse("[]").RootElement));
    }
}

public class ToolCatalogTests
{
    [Fact]
    public void Names_are_unique_and_schemas_are_closed_objects()
    {
        var names = ToolCatalog.All.Select(t => t.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        foreach (var t in ToolCatalog.All)
        {
            Assert.Equal("object", t.InputSchema.GetProperty("type").GetString());
            Assert.False(t.InputSchema.GetProperty("additionalProperties").GetBoolean());
            var props = t.InputSchema.GetProperty("properties");
            foreach (var r in t.InputSchema.GetProperty("required").EnumerateArray())
            {
                Assert.True(props.TryGetProperty(r.GetString()!, out _), $"{t.Name}: required {r} not in properties");
            }

            Assert.False(string.IsNullOrWhiteSpace(t.Description));
        }

        Assert.Subset(names.ToHashSet(), ToolCatalog.Acting.ToHashSet());
        Assert.Subset(names.ToHashSet(), ToolCatalog.TeachingSafe.ToHashSet());
        Assert.Empty(ToolCatalog.Acting.Intersect(ToolCatalog.TeachingSafe));
    }
}

internal sealed class TestGate : ISafetyGate
{
    public bool Approve { get; set; } = true;

    public List<ReviewRequest> Reviews { get; } = [];

    public int Checkpoints { get; private set; }

    public Task CheckpointAsync(CancellationToken cancellationToken = default)
    {
        Checkpoints++;
        return Task.CompletedTask;
    }

    public Task<bool> ReviewAsync(ReviewRequest request, CancellationToken cancellationToken = default)
    {
        Reviews.Add(request);
        return Task.FromResult(Approve);
    }
}

internal sealed class FixedPolicy(RiskLevel level, string reason = "test") : IRiskPolicy
{
    public List<ActionContext> Seen { get; } = [];

    public RiskAssessment Assess(ActionContext context)
    {
        Seen.Add(context);
        return new RiskAssessment(level, reason);
    }
}

[Trait("Category", "Desktop")]
[Collection("Desktop")]
public sealed class ExecutorDesktopTests : IDisposable
{
    private readonly TestWindow _w;
    private readonly ScreenObserver _observer = new();
    private readonly TestGate _gate = new();
    private readonly MemoryLog _log = new();

    public ExecutorDesktopTests(TestWindowFixture f)
    {
        _w = f.Window;
        _observer.TargetSelector = () => new WindowInfo(_w.Handle, "Skywin UIA test", "testhost", Environment.ProcessId, ScreenCapture.WindowBounds(_w.Handle));
        _w.Ui(() =>
        {
            _w.TextBox.Text = "hello";
            _w.CheckBox.Checked = true;
        });
    }

    public void Dispose() => _observer.Dispose();

    private ActionExecutor Executor(IRiskPolicy? policy = null) =>
        new(_observer, _gate, policy ?? new FixedPolicy(RiskLevel.Safe), _log, new ExecutorOptions { IsBlockedPoint = (_, _) => false, SettleMax = TimeSpan.FromMilliseconds(300) });

    private async Task<int> IdOf(string role, string name)
    {
        var obs = await Task.Run(() => _observer.Observe(forceFull: true));
        return obs!.Snapshot.Root.DescendantsAndSelf().First(n => n.Role == role && n.Name == name).Id;
    }

    private static ToolCall Call(string tool, object args) => new("c1", tool, JsonSerializer.SerializeToElement(args));

    [Fact]
    public async Task Invoke_set_value_and_toggle_work_through_uia()
    {
        var ex = Executor();
        var before = _w.Clicks;

        var r1 = await ex.ExecuteAsync(Call(ToolCatalog.Invoke, new { id = await IdOf("button", "Click me") }), default);
        var r2 = await ex.ExecuteAsync(Call(ToolCatalog.SetValue, new { id = await IdOf("edit", "Greeting"), text = "set by uia" }), default);
        var r3 = await ex.ExecuteAsync(Call(ToolCatalog.Toggle, new { id = await IdOf("checkbox", "Remember") }), default);

        Assert.False(r1.IsError, r1.Text);
        Assert.False(r2.IsError, r2.Text);
        Assert.False(r3.IsError, r3.Text);
        await WaitUntil(() => _w.Clicks == before + 1);
        Assert.Equal("set by uia", (string)_w.Form.Invoke(() => _w.TextBox.Text));
        Assert.False((bool)_w.Form.Invoke(() => _w.CheckBox.Checked));
        Assert.Equal(3, _gate.Checkpoints);
    }

    [Fact]
    public async Task Dry_run_changes_nothing_and_says_so()
    {
        var ex = Executor();
        ex.DryRun = true;
        ActionPreview? preview = null;
        ex.Previewing += p => preview = p;

        var r = await ex.ExecuteAsync(Call(ToolCatalog.SetValue, new { id = await IdOf("edit", "Greeting"), text = "nope" }), default);

        Assert.StartsWith("Dry run", r.Text, StringComparison.Ordinal);
        Assert.Equal("hello", (string)_w.Form.Invoke(() => _w.TextBox.Text));
        Assert.NotNull(preview);
        Assert.False(preview!.Target.IsEmpty);
    }

    [Fact]
    public async Task Blocked_and_declined_actions_never_run()
    {
        var id = await IdOf("edit", "Greeting");
        var blocked = await Executor(new FixedPolicy(RiskLevel.Blocked, "password manager")).ExecuteAsync(Call(ToolCatalog.SetValue, new { id, text = "x" }), default);

        _gate.Approve = false;
        var declined = await Executor(new FixedPolicy(RiskLevel.NeedsReview, "sends a message")).ExecuteAsync(Call(ToolCatalog.SetValue, new { id, text = "y" }), default);

        Assert.True(blocked.IsError);
        Assert.Contains("password manager", blocked.Text, StringComparison.Ordinal);
        Assert.True(declined.IsError);
        Assert.Single(_gate.Reviews);
        Assert.Equal("hello", (string)_w.Form.Invoke(() => _w.TextBox.Text));
        Assert.Equal(0, _gate.Checkpoints);
    }

    [Fact]
    public async Task Approved_review_runs_the_action()
    {
        var id = await IdOf("edit", "Greeting");
        var r = await Executor(new FixedPolicy(RiskLevel.NeedsReview)).ExecuteAsync(Call(ToolCatalog.SetValue, new { id, text = "approved" }), default);
        Assert.False(r.IsError, r.Text);
        Assert.Equal("approved", (string)_w.Form.Invoke(() => _w.TextBox.Text));
    }

    [Fact]
    public async Task Bad_arguments_and_unknown_ids_come_back_as_errors()
    {
        var ex = Executor();
        await IdOf("edit", "Greeting");
        Assert.True((await ex.ExecuteAsync(Call(ToolCatalog.Invoke, new { id = 99999 }), default)).IsError);
        Assert.True((await ex.ExecuteAsync(Call(ToolCatalog.Click, new { }), default)).IsError);
        Assert.True((await ex.ExecuteAsync(Call(ToolCatalog.PressKeys, new { keys = "ctrl+banana" }), default)).IsError);
        Assert.True((await ex.ExecuteAsync(Call(ToolCatalog.Look, new { }), default)).IsError);
    }

    [Fact]
    public async Task Mouse_click_and_keyboard_typing_reach_the_window()
    {
        var previous = InputInjector.ForegroundRoot();
        try
        {
            await _w.TakeForegroundAsync();
            var ex = Executor();
            ex.MouseSpeed = MouseSpeed.Instant;
            var before = _w.Clicks;

            var click = await ex.ExecuteAsync(Call(ToolCatalog.Click, new { id = await IdOf("button", "Click me") }), default);
            Assert.False(click.IsError, click.Text);
            await WaitUntil(() => _w.Clicks == before + 1);

            _w.Ui(() => _w.TextBox.Text = string.Empty);
            var type = await ex.ExecuteAsync(Call(ToolCatalog.TypeText, new { id = await IdOf("edit", "Greeting"), text = "Grüße 👋 ok" }), default);
            Assert.False(type.IsError, type.Text);
            await WaitUntil(() => (string)_w.Form.Invoke(() => _w.TextBox.Text) == "Grüße 👋 ok");
        }
        finally
        {
            if (previous != 0)
            {
                await WindowControl.FocusAsync(previous, default);
            }
        }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 40 && !condition(); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(condition());
    }
}
