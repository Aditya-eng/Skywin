using Skywin.Core;
using Skywin.Safety;

namespace Skywin.Tests;

public sealed class SafetyControllerTests : IDisposable
{
    private readonly FakeInputSource _source = new();
    private readonly FakeReleaser _releaser = new();
    private readonly MemoryLog _log = new();
    private readonly SafetyController _c;

    public SafetyControllerTests() => _c = new SafetyController(_source, _releaser, _log);

    public void Dispose() => _c.Dispose();

    [Fact]
    public void Starts_idle_and_ignores_input()
    {
        _source.Raise(Ev.HumanKey(VirtualKeys.Escape, 0));
        _source.Raise(Ev.HumanKey(VirtualKeys.Escape, 100));
        Assert.Equal(SessionState.Idle, _c.State);
    }

    [Fact]
    public void Esc_twice_stops_session_and_cancels_token()
    {
        _c.StartSession("demo");
        var token = _c.SessionToken;

        _source.Raise(Ev.HumanKey(VirtualKeys.Escape, 1000));
        _source.Raise(Ev.HumanKey(VirtualKeys.Escape, 1200));

        Assert.Equal(SessionState.Stopped, _c.State);
        Assert.True(token.IsCancellationRequested);
        Assert.Contains(_log.Entries, e => e is { Kind: ActionKind.Safety, Name: "stop", Detail: "Esc pressed twice" });
    }

    [Fact]
    public void Slow_esc_presses_only_pause()
    {
        _c.StartSession("demo");
        _source.Raise(Ev.HumanKey(VirtualKeys.Escape, 0));
        _source.Raise(Ev.HumanKey(VirtualKeys.Escape, 5000));
        Assert.Equal(SessionState.Paused, _c.State);
    }

    [Fact]
    public void Agent_pressing_esc_twice_does_not_trigger_kill_switch()
    {
        _c.StartSession("demo");
        _source.Raise(Ev.AgentKey(VirtualKeys.Escape, t: 0));
        _source.Raise(Ev.AgentKey(VirtualKeys.Escape, down: false, t: 10));
        _source.Raise(Ev.AgentKey(VirtualKeys.Escape, t: 20));
        Assert.Equal(SessionState.Running, _c.State);
    }

    [Fact]
    public void Human_input_pauses_and_releases_held_agent_keys()
    {
        _c.StartSession("demo");
        _source.Raise(Ev.AgentKey(0x11));            // agent holding Ctrl
        _source.Raise(Ev.HumanClick());

        Assert.Equal(SessionState.Paused, _c.State);
        var call = Assert.Single(_releaser.Calls);
        Assert.Equal([0x11], call.Keys);
    }

    [Fact]
    public void Esc_twice_while_paused_still_stops()
    {
        _c.StartSession("demo");
        _source.Raise(Ev.HumanMove(0, 0));
        _source.Raise(Ev.HumanMove(50, 50));
        Assert.Equal(SessionState.Paused, _c.State);

        _source.Raise(Ev.HumanKey(VirtualKeys.Escape, 100));
        _source.Raise(Ev.HumanKey(VirtualKeys.Escape, 300));
        Assert.Equal(SessionState.Stopped, _c.State);
    }

    [Fact]
    public async Task Checkpoint_passes_when_running_waits_when_paused_resumes()
    {
        _c.StartSession("demo");
        await _c.CheckpointAsync();

        _c.Pause("test");
        var pending = _c.CheckpointAsync();
        await Task.Delay(50);
        Assert.False(pending.IsCompleted);

        Assert.True(_c.Resume());
        await pending.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Checkpoint_throws_when_stopped_while_waiting()
    {
        _c.StartSession("demo");
        _c.Pause("test");
        var pending = _c.CheckpointAsync();

        _c.Stop("test");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Checkpoint_throws_before_any_session() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _c.CheckpointAsync());

    [Fact]
    public void Cannot_start_twice_but_can_restart_after_stop()
    {
        var first = _c.StartSession("a");
        Assert.Throws<InvalidOperationException>(() => _c.StartSession("b"));
        _c.Stop("done");
        var second = _c.StartSession("c");
        Assert.NotEqual(first, second);
        Assert.False(_c.SessionToken.IsCancellationRequested);
    }

    [Fact]
    public void Resume_resets_takeover_anchor()
    {
        _c.StartSession("demo");
        _source.Raise(Ev.HumanMove(0, 0));
        _source.Raise(Ev.HumanMove(100, 0));
        Assert.Equal(SessionState.Paused, _c.State);

        _c.Resume();
        _source.Raise(Ev.HumanMove(101, 0)); // new anchor, not a takeover
        Assert.Equal(SessionState.Running, _c.State);
    }

    [Fact]
    public void State_changes_are_reported_in_order()
    {
        var seen = new List<SessionState>();
        _c.StateChanged += (s, _) => seen.Add(s);

        _c.StartSession("demo");
        _c.Pause("x");
        _c.Resume();
        _c.Stop("y");

        Assert.Equal([SessionState.Running, SessionState.Paused, SessionState.Running, SessionState.Stopped], seen);
    }
}
