using Skywin.Perception.Capture;
using Skywin.Perception.Uia;

namespace Skywin.Tests;

internal static class Ui
{
    private static int _next = 100;

    public static UiNode N(string role, string name = "", params UiNode[] children) =>
        new(Interlocked.Increment(ref _next), role, name, null, null, new PixelRect(0, 0, 10, 10), UiState.None, children);

    public static UiNode With(this UiNode n, UiState s) => n with { State = n.State | s };

    public static UiSnapshot Snap(UiNode root) => new(root, "testapp", 1, TimeSpan.Zero);
}

public class UiTreeFormatterTests
{
    private static readonly FormatOptions NoBounds = new() { IncludeBounds = false };

    [Fact]
    public void Unnamed_panes_are_hidden_and_children_move_up()
    {
        var save = Ui.N("button", "Save");
        var root = Ui.N("window", "Doc", Ui.N("pane", "", Ui.N("group", "", save)));

        var text = UiTreeFormatter.Format(Ui.Snap(root), NoBounds);

        Assert.Equal($"app=testapp\n#{root.Id} window \"Doc\"\n #{save.Id} button \"Save\"\n", text);
    }

    [Fact]
    public void Offscreen_subtrees_noise_and_duplicate_labels_are_dropped()
    {
        var btn = Ui.N("button", "OK", Ui.N("text", "OK"));
        var root = Ui.N("window", "W", btn, Ui.N("separator"), Ui.N("list", "Hidden", Ui.N("listitem", "x")).With(UiState.Offscreen));

        var lines = UiTreeFormatter.Lines(root, NoBounds, out _);

        Assert.Equal([root.Id, btn.Id], lines.Select(l => l.Id));
    }

    [Fact]
    public void Password_values_are_never_printed()
    {
        var pw = Ui.N("edit", "Password").With(UiState.Password) with { Value = "hunter2" };
        var line = UiTreeFormatter.Line(pw, NoBounds);
        Assert.DoesNotContain("hunter2", line, StringComparison.Ordinal);
        Assert.Contains("value=<hidden>", line, StringComparison.Ordinal);
    }

    [Fact]
    public void States_values_and_bounds_are_printed()
    {
        var n = new UiNode(7, "checkbox", "Wrap", null, null, new PixelRect(5, 6, 70, 20), UiState.Checked | UiState.Focused, []);
        Assert.Equal("#7 checkbox \"Wrap\" focused checked @5,6,70,20", UiTreeFormatter.Line(n, new FormatOptions()));

        var e = Ui.N("edit", "Search") with { Value = "line one\n\n  line \"two\"" };
        Assert.EndsWith("value=\"line one line 'two'\"", UiTreeFormatter.Line(e, NoBounds), StringComparison.Ordinal);
    }

    [Fact]
    public void Long_text_is_truncated_with_count()
    {
        var n = Ui.N("text", new string('a', 150));
        Assert.Contains("…(+50 chars)", UiTreeFormatter.Line(n, NoBounds), StringComparison.Ordinal);
    }

    [Fact]
    public void Element_budget_reports_omitted_count()
    {
        var items = Enumerable.Range(0, 10).Select(i => Ui.N("listitem", $"item {i}")).ToArray();
        var root = Ui.N("window", "W", Ui.N("list", "L", items));

        var text = UiTreeFormatter.Format(Ui.Snap(root), new FormatOptions { MaxElements = 5, IncludeBounds = false });

        Assert.Equal(5, text.Split('\n').Count(l => l.Contains('#', StringComparison.Ordinal)));
        Assert.Contains("… 7 more elements not shown", text, StringComparison.Ordinal);
    }
}

public class ElementRegistryTests
{
    [Fact]
    public void Same_runtime_id_gets_same_short_id()
    {
        var r = new ElementRegistry();
        var a = r.IdFor([42, 1, 7]);
        var b = r.IdFor([42, 1, 8]);
        Assert.Equal(a, r.IdFor([42, 1, 7]));
        Assert.NotEqual(a, b);

        r.Clear();
        Assert.Equal(1, r.IdFor([9]));
    }

    [Fact]
    public void Missing_runtime_id_always_gets_fresh_id() =>
        Assert.NotEqual(new ElementRegistry() is var r ? r.IdFor(null) : 0, r.IdFor(null));
}

public class UiTreeDiffTests
{
    [Fact]
    public void Reports_added_removed_and_changed_elements()
    {
        var o = new FormatOptions { IncludeBounds = false };
        UiNode Btn(int id, string name) => new(id, "button", name, null, null, default, UiState.None, []);
        UiNode Win(params UiNode[] c) => new(1, "window", "W", null, null, default, UiState.None, c);

        var before = Win(Btn(2, "Save"), Btn(3, "Cancel"));
        var after = Win(Btn(2, "Saving…"), Btn(4, "Undo"));

        var diff = UiTreeDiff.Diff(before, after, o);

        Assert.Equal("~ #2 button \"Saving…\"\n+ #4 button \"Undo\"\n- #3 button \"Cancel\"\n", diff);
        Assert.Equal(string.Empty, UiTreeDiff.Diff(before, before, o));
    }
}

public class FrameSignatureTests
{
    private static byte[] Solid(int w, int h, byte v) => Enumerable.Repeat(v, w * h * 4).ToArray();

    [Fact]
    public void Identical_frames_show_no_change()
    {
        var px = Solid(64, 64, 120);
        var a = FrameSignature.Compute(px, 64, 64, 256, grid: 8);
        var b = FrameSignature.Compute(px, 64, 64, 256, grid: 8);
        Assert.False(a.CompareTo(b).Any);
    }

    [Fact]
    public void Changed_block_is_located()
    {
        var before = Solid(64, 64, 0);
        var after = Solid(64, 64, 0);
        for (var y = 40; y < 56; y++)
        {
            for (var x = 8; x < 24; x++)
            {
                after.AsSpan((y * 256) + (x * 4), 4).Fill(255);
            }
        }

        var change = FrameSignature.Compute(before, 64, 64, 256, 8).CompareTo(FrameSignature.Compute(after, 64, 64, 256, 8));

        Assert.Equal(4, change.ChangedCells);
        Assert.Equal(new PixelRect(8, 40, 16, 16), change.Region);
    }

    [Fact]
    public void Different_sizes_count_as_full_change()
    {
        var a = FrameSignature.Compute(Solid(8, 8, 0), 8, 8, 32, 4);
        var b = FrameSignature.Compute(Solid(16, 8, 0), 16, 8, 64, 4);
        Assert.Equal(1.0, a.CompareTo(b).ChangedFraction);
    }
}
