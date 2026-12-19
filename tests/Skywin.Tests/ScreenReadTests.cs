using Skywin.Perception;
using Skywin.Perception.Windows;

namespace Skywin.Tests;

public class ScreenReadTests
{
    [Fact]
    public void A_window_that_is_gone_gives_an_unreadable_view_instead_of_an_exception()
    {
        using var observer = new ScreenObserver { ReadBudget = TimeSpan.FromSeconds(1.5) };
        var calls = 0;
        var gone = new WindowInfo(unchecked((nint)0x7FFF_FFF0), "Closed window", "ghost", 0, default);
        observer.TargetSelector = () =>
        {
            calls++;
            return gone;
        };
        var slow = new List<int>();
        observer.SlowRead += (_, _, failures) => slow.Add(failures);

        var obs = observer.Observe();

        Assert.NotNull(obs);
        Assert.Contains("view=\"unreadable\"", obs.Text, StringComparison.Ordinal);
        Assert.True(obs.NeedsPixels);
        Assert.True(calls > 1, "each retry should pick the target window again");
        Assert.True(slow.Single() > 1);
    }
}
