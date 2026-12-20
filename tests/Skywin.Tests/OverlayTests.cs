using System.Windows.Threading;
using Skywin.Overlay;
using Skywin.Perception.Capture;
using Skywin.Perception.Windows;

namespace Skywin.Tests;

[Trait("Category", "Desktop")]
[Collection("Desktop")]
public sealed class OverlayDesktopTests(TestWindowFixture fixture)
{
    /// <summary>Runs an overlay on its own STA dispatcher thread, like the app's UI thread.</summary>
    private sealed class OverlayThread : IDisposable
    {
        private readonly Thread _thread;
        private Dispatcher? _dispatcher;
        private ScreenOverlay? _overlay;

        public OverlayThread(bool excludeFromCapture)
        {
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                _dispatcher = Dispatcher.CurrentDispatcher;
                _overlay = new ScreenOverlay(excludeFromCapture);
                ready.Set();
                Dispatcher.Run();
            });
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.IsBackground = true;
            _thread.Start();
            ready.Wait(TimeSpan.FromSeconds(10));
        }

        public void Do(Action<ScreenOverlay> action) => _dispatcher!.Invoke(() => action(_overlay!));

        public void Dispose()
        {
            _dispatcher!.Invoke(() => _overlay!.Dispose());
            _dispatcher.InvokeShutdown();
            _thread.Join(TimeSpan.FromSeconds(5));
        }
    }

    private static int PinkPixels(Frame f)
    {
        var n = 0;
        for (var i = 0; i + 3 < f.Pixels.Length; i += 4)
        {
            // BGRA, accent #E91E63
            if (Math.Abs(f.Pixels[i + 2] - 0xE9) < 24 && Math.Abs(f.Pixels[i + 1] - 0x1E) < 24 && Math.Abs(f.Pixels[i] - 0x63) < 24)
            {
                n++;
            }
        }

        return n;
    }

    private async Task<int> PinkWithOverlay(bool excludeFromCapture)
    {
        var w = fixture.Window;
        await w.TakeForegroundAsync();
        var b = ScreenCapture.WindowBounds(w.Handle);
        using var overlay = new OverlayThread(excludeFromCapture);
        overlay.Do(o =>
        {
            o.Annotate(MarkShape.Box, b.X + 20, b.Y + 40, b.Width - 40, b.Height - 80, "click here");
            o.Annotate(MarkShape.Circle, b.X + 40, b.Y + 60, 40, 20, null);
        });
        await Task.Delay(400);

        // Hit testing must pass through the overlay to the window underneath. Another app can pop
        // above the test window on a machine in use, so re-take the foreground before giving up.
        var (cx, cy) = (b.X + (b.Width / 2), b.Y + (b.Height / 2));
        var hit = WindowList.RootAt(cx, cy);
        for (var attempt = 0; attempt < 3 && hit != w.Handle; attempt++)
        {
            await w.TakeForegroundAsync();
            await Task.Delay(200);
            hit = WindowList.RootAt(cx, cy);
        }

        Assert.True(hit == w.Handle, $"expected the test window under the overlay, found a window of {WindowList.ProcessOf(hit)} (\"{WindowList.Title(hit)}\")");

        return PinkPixels(ScreenCapture.Capture(b));
    }

    [Fact]
    public async Task Overlay_draws_but_is_click_through_and_hidden_from_capture()
    {
        var visible = await PinkWithOverlay(excludeFromCapture: false);
        Assert.True(visible > 200, $"control run: expected the overlay's marks in the capture, found {visible} pink pixels");

        var hidden = await PinkWithOverlay(excludeFromCapture: true);
        Assert.Equal(0, hidden);
    }

    [Fact]
    public async Task Recordings_can_show_the_overlay_while_Skywins_own_captures_leave_it_out()
    {
        var w = fixture.Window;
        await w.TakeForegroundAsync();
        var b = ScreenCapture.WindowBounds(w.Handle);
        var previousHook = ScreenCapture.HideOwnWindows;
        ScreenCapture.HideOwnWindows = OverlayCapture.HideForOwnCapture;
        try
        {
            using var overlay = new OverlayThread(excludeFromCapture: true);
            overlay.Do(o => o.Annotate(MarkShape.Box, b.X + 20, b.Y + 40, b.Width - 40, b.Height - 80, "recorded"));
            await Task.Delay(400);

            // Default: hidden from every capture, a recorder's included (what OBS sees = includeOwnWindows).
            Assert.Equal(0, PinkPixels(ScreenCapture.Capture(b, includeOwnWindows: true)));

            OverlayCapture.Recordable = true;
            await Task.Delay(300);
            var recorded = PinkPixels(ScreenCapture.Capture(b, includeOwnWindows: true));
            var own = PinkPixels(ScreenCapture.Capture(b)); // the agent's own screenshot / OCR
            var after = PinkPixels(ScreenCapture.Capture(b, includeOwnWindows: true));

            Assert.True(recorded > 200, $"recorders should see the overlay; found {recorded} pink pixels");
            Assert.Equal(0, own);
            Assert.True(after > 200, $"the overlay should be back in recordings right after Skywin's capture; found {after} pink pixels");

            OverlayCapture.Recordable = false;
            await Task.Delay(300);
            Assert.Equal(0, PinkPixels(ScreenCapture.Capture(b, includeOwnWindows: true)));
        }
        finally
        {
            OverlayCapture.Recordable = false;
            ScreenCapture.HideOwnWindows = previousHook;
        }
    }

    [Fact]
    public void Covers_every_monitor()
    {
        using var overlay = new OverlayThread(true);
        var count = 0;
        overlay.Do(o => count = o.Screens.Count);
        Assert.Equal(System.Windows.Forms.Screen.AllScreens.Length, count);
    }
}
