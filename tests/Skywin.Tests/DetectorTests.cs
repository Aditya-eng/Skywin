using Skywin.Safety;

namespace Skywin.Tests;

public class DoubleTapDetectorTests
{
    private readonly DoubleTapDetector _d = new(TimeSpan.FromMilliseconds(500));

    [Fact]
    public void Two_taps_inside_window_fire() => Assert.True(_d.Tap(1000) is false && _d.Tap(1400));

    [Fact]
    public void Two_taps_outside_window_do_not_fire()
    {
        Assert.False(_d.Tap(1000));
        Assert.False(_d.Tap(1501));
    }

    [Fact]
    public void Slow_tap_becomes_new_first_tap()
    {
        Assert.False(_d.Tap(0));
        Assert.False(_d.Tap(2000));
        Assert.True(_d.Tap(2300));
    }

    [Fact]
    public void Triple_tap_fires_once()
    {
        Assert.False(_d.Tap(0));
        Assert.True(_d.Tap(100));
        Assert.False(_d.Tap(200));
    }

    [Fact]
    public void Clock_going_backwards_does_not_fire()
    {
        Assert.False(_d.Tap(1000));
        Assert.False(_d.Tap(900));
    }
}

public class TakeoverDetectorTests
{
    private readonly TakeoverDetector _d = new(jitterPx: 4);

    [Fact]
    public void Agent_events_never_count()
    {
        Assert.False(_d.IsTakeover(Ev.AgentKey(0x41)));
        Assert.False(_d.IsTakeover(Ev.AgentMove(500, 500)));
        Assert.False(_d.IsTakeover(Ev.AgentButton(MouseButton.Left)));
    }

    [Fact]
    public void Human_key_and_click_count()
    {
        Assert.True(_d.IsTakeover(Ev.HumanKey(0x41)));
        Assert.True(_d.IsTakeover(Ev.HumanClick()));
    }

    [Fact]
    public void Human_key_release_does_not_count() => Assert.False(_d.IsTakeover(Ev.HumanKeyUp(0x41)));

    [Fact]
    public void Input_injected_by_other_programs_counts_as_human() =>
        Assert.True(_d.IsTakeover(Ev.ForeignInjectedKey(0x41)));

    [Fact]
    public void Small_mouse_jitter_is_ignored_large_move_counts()
    {
        Assert.False(_d.IsTakeover(Ev.HumanMove(100, 100)));
        Assert.False(_d.IsTakeover(Ev.HumanMove(103, 102)));
        Assert.True(_d.IsTakeover(Ev.HumanMove(110, 100)));
    }

    [Fact]
    public void Human_move_is_measured_from_where_agent_left_cursor()
    {
        Assert.False(_d.IsTakeover(Ev.HumanMove(0, 0)));
        Assert.False(_d.IsTakeover(Ev.AgentMove(800, 600)));
        Assert.False(_d.IsTakeover(Ev.HumanMove(801, 601)));
        Assert.True(_d.IsTakeover(Ev.HumanMove(820, 600)));
    }
}

public class HeldInputTrackerTests
{
    [Fact]
    public void Tracks_only_agent_presses_and_clears_on_take()
    {
        var t = new HeldInputTracker();
        t.Observe(Ev.AgentKey(0x11));                 // Ctrl down
        t.Observe(Ev.AgentKey(0x41));                 // A down
        t.Observe(Ev.AgentKey(0x41, down: false));    // A up
        t.Observe(Ev.HumanKey(0x10));                 // human Shift: not ours
        t.Observe(Ev.AgentButton(MouseButton.Left));

        var (keys, buttons) = t.TakeAll();
        Assert.Equal([0x11], keys);
        Assert.Equal([MouseButton.Left], buttons);

        var (k2, b2) = t.TakeAll();
        Assert.Empty(k2);
        Assert.Empty(b2);
    }
}
