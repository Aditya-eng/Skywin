using System.Windows.Forms;
using Skywin.Perception.Capture;
using Skywin.Perception.Uia;
using Xunit.Abstractions;

namespace Skywin.Tests;

/// <summary>A small WinForms window on its own STA thread, shown without taking focus.</summary>
public sealed class TestWindow : IDisposable
{
    private readonly Thread _thread;

    public TestWindow()
    {
        // Physical pixels everywhere, as in the app (its manifest is per-monitor DPI aware).
        _ = SetProcessDpiAwarenessContext(-4);
        var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            Form = new QuietForm
            {
                Text = "Skywin UIA test",
                StartPosition = FormStartPosition.Manual,
                Location = new System.Drawing.Point(40, 40),
                ClientSize = new System.Drawing.Size(360, 200),
                TopMost = true,
                ShowInTaskbar = false,
            };
            Button = new Button { Text = "Click me", Location = new(10, 10), Width = 100 };
            Button.Click += (_, _) => Interlocked.Increment(ref _clicks);
            TextBox = new TextBox { Text = "hello", Location = new(10, 50), Width = 200, AccessibleName = "Greeting" };
            Password = new TextBox { Text = "secret", UseSystemPasswordChar = true, Location = new(10, 90), Width = 200, AccessibleName = "Password" };
            CheckBox = new CheckBox { Text = "Remember", Checked = true, Location = new(10, 130) };
            Form.Controls.AddRange([Button, TextBox, Password, CheckBox]);
            Form.Shown += (_, _) => ready.Set();
            Application.Run(Form);
        });
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.IsBackground = true;
        _thread.Start();
        ready.Wait(TimeSpan.FromSeconds(10));
        Handle = (nint)Form.Invoke(() => Form.Handle);
    }

    private int _clicks;

    public int Clicks => Volatile.Read(ref _clicks);

    public Form Form { get; private set; } = null!;

    public Button Button { get; private set; } = null!;

    public TextBox TextBox { get; private set; } = null!;

    public TextBox Password { get; private set; } = null!;

    public CheckBox CheckBox { get; private set; } = null!;

    public nint Handle { get; }

    public void Ui(Action action)
    {
        var call = Form.BeginInvoke(action);
        Assert.True(call.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(10)), "the test window's UI thread is not responding");
        Form.EndInvoke(call);
    }

    /// <summary>
    /// Brings this window to the front so injected input can reach the desktop. Fails with a clear
    /// message when an elevated window keeps the foreground (Windows then drops injected input).
    /// </summary>
    public async Task TakeForegroundAsync()
    {
        await Skywin.Actuation.WindowControl.FocusAsync(Handle, default);
        var fg = Skywin.Actuation.InputInjector.ForegroundRoot();
        Assert.False(
            Skywin.Actuation.Elevation.IsAboveUs(fg),
            $"An elevated window ({Skywin.Perception.Windows.WindowList.ProcessOf(fg)}) has the foreground; Windows blocks injected input. Click a normal window and rerun.");
    }

    public void Dispose()
    {
        Form.Invoke(Form.Close);
        _thread.Join(TimeSpan.FromSeconds(5));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(nint value);

    private sealed class QuietForm : Form
    {
        protected override bool ShowWithoutActivation => true;
    }
}

[Trait("Category", "Desktop")]
[Collection("Desktop")]
public sealed class UiaDesktopTests
{
    private readonly TestWindow _w;
    private readonly ITestOutputHelper _output;

    public UiaDesktopTests(TestWindowFixture f, ITestOutputHelper output)
    {
        _w = f.Window;
        _output = output;
    }

    [Fact]
    public async Task Reads_controls_values_and_states_and_hides_passwords()
    {
        var reader = new UiaTreeReader(new ElementRegistry());
        var snap = await Task.Run(() => reader.ReadWindow(_w.Handle));
        var nodes = snap.Root.DescendantsAndSelf().ToList();

        Assert.Equal("testhost", snap.ProcessName);
        Assert.Equal("window", snap.Root.Role);
        Assert.Contains(nodes, n => n is { Role: "button", Name: "Click me" });
        Assert.Contains(nodes, n => n is { Role: "edit", Name: "Greeting", Value: "hello" });
        var pw = Assert.Single(nodes, n => n.Role == "edit" && n.Name == "Password");
        Assert.True(pw.State.HasFlag(UiState.Password));
        Assert.Null(pw.Value);
        Assert.Contains(nodes, n => n.Role == "checkbox" && n.State.HasFlag(UiState.Checked));

        var text = UiTreeFormatter.Format(snap);
        _output.WriteLine($"{snap.Count} elements in {snap.Elapsed.TotalMilliseconds:F1} ms\n{text}");
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ids_are_stable_and_diff_shows_the_change()
    {
        var reader = new UiaTreeReader(new ElementRegistry());
        var before = await Task.Run(() => reader.ReadWindow(_w.Handle));
        var buttonId = before.Root.DescendantsAndSelf().Single(n => n.Role == "button" && n.Name == "Click me").Id;

        _w.Ui(() => _w.CheckBox.Checked = false);
        var after = await Task.Run(() => reader.ReadWindow(_w.Handle));
        _w.Ui(() => _w.CheckBox.Checked = true);

        Assert.Equal(buttonId, after.Root.DescendantsAndSelf().Single(n => n.Role == "button" && n.Name == "Click me").Id);
        var diff = UiTreeDiff.Diff(before.Root, after.Root);
        Assert.Contains("~ #", diff, StringComparison.Ordinal);
        Assert.Contains("checkbox \"Remember\" unchecked", diff, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Watcher_reports_changes_inside_the_window()
    {
        using var watcher = await Task.Run(() =>
        {
            var w = new UiaChangeWatcher();
            w.Watch(_w.Handle);
            return w;
        });

        var changed = watcher.WaitForChangeAsync(TimeSpan.FromSeconds(5));
        _w.Ui(() => _w.TextBox.Text = "changed " + Environment.TickCount);

        Assert.True(await changed);
        _w.Ui(() => _w.TextBox.Text = "hello");
        Assert.True(await watcher.WaitForQuietAsync(TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public void Capture_and_set_of_marks_produce_an_image()
    {
        var bounds = ScreenCapture.WindowBounds(_w.Handle);
        Assert.False(bounds.IsEmpty);

        var frame = ScreenCapture.Capture(bounds);
        Assert.Equal(bounds.Width * bounds.Height * 4, frame.Pixels.Length);

        var snap = new UiaTreeReader(new ElementRegistry()).ReadWindow(_w.Handle);
        var marks = SetOfMarks.MarkableNodes(snap.Root, bounds);
        Assert.NotEmpty(marks);

        using var bmp = SetOfMarks.Draw(frame, marks);
        var jpeg = SetOfMarks.EncodeJpeg(bmp);
        Assert.True(jpeg.Length > 1000);
        Assert.Equal(0xFF, jpeg[0]);
        Assert.Equal(0xD8, jpeg[1]);
    }
}

public sealed class TestWindowFixture : IDisposable
{
    public TestWindow Window { get; } = new();

    public void Dispose() => Window.Dispose();
}

/// <summary>Desktop tests share one window and never run in parallel (they move the real mouse and focus).</summary>
[CollectionDefinition("Desktop", DisableParallelization = true)]
public sealed class DesktopTestGroup : ICollectionFixture<TestWindowFixture>;
