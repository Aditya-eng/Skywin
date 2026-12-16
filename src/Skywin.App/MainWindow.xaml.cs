using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Skywin.Core;
using Skywin.Safety;
using Forms = System.Windows.Forms;

namespace Skywin.App;

/// <summary>Control panel: session status, start/pause/stop, and the local activity feed.</summary>
public partial class MainWindow : Window
{
    private const int MaxActivityRows = 200;

    private readonly SafetyController _safety;
    private readonly JsonlActionLog _log;
    private readonly Forms.NotifyIcon _tray;

    /// <summary>Creates the panel.</summary>
    public MainWindow(SafetyController safety, JsonlActionLog log)
    {
        _safety = safety;
        _log = log;
        InitializeComponent();

        _safety.StateChanged += (state, reason) => Dispatcher.BeginInvoke(() => ShowState(state, reason));
        _log.Appended += r => Dispatcher.BeginInvoke(() => AddActivity(r));

        _tray = CreateTray();
        Loaded += (_, _) => PlaceBottomRight();
        Closed += (_, _) => _tray.Dispose();
    }

    private Forms.NotifyIcon CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Show Skywin", null, (_, _) => Dispatcher.Invoke(ShowPanel));
        menu.Items.Add("Stop session", null, (_, _) => _safety.Stop("Stopped from tray"));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Dispatcher.Invoke(Close));

        var tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Shield,
            Text = "Skywin (idle)",
            ContextMenuStrip = menu,
            Visible = true,
        };
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowPanel);
        return tray;
    }

    private void ShowPanel()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void PlaceBottomRight()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 16;
        Top = area.Bottom - ActualHeight - 16;
    }

    private void OnStart(object sender, RoutedEventArgs e)
    {
        var goal = string.IsNullOrWhiteSpace(GoalBox.Text) ? "demo" : GoalBox.Text.Trim();
        var id = _safety.StartSession(goal);
        _ = RunDemoSessionAsync(id, _safety.SessionToken);
    }

    private void OnPauseResume(object sender, RoutedEventArgs e)
    {
        if (_safety.State == SessionState.Paused)
        {
            _safety.Resume();
        }
        else
        {
            _safety.Pause("Paused from panel");
        }
    }

    private void OnStop(object sender, RoutedEventArgs e) => _safety.Stop("Stop button");

    /// <summary>
    /// Stand-in for the agent loop until M4: honours every checkpoint, never injects input.
    /// </summary>
    private async Task RunDemoSessionAsync(string sessionId, CancellationToken token)
    {
        try
        {
            for (var i = 1; i <= 120; i++)
            {
                await _safety.CheckpointAsync(token).ConfigureAwait(false);
                _log.Append(ActionKind.Tool, "noop", $"heartbeat {i}", sessionId);
                await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
            }

            _safety.Stop("Demo finished");
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user or the kill switch: nothing else to do.
        }
    }

    private void ShowState(SessionState state, string reason)
    {
        var (text, color) = state switch
        {
            SessionState.Running => ("Running", Color.FromRgb(0x2E, 0x7D, 0x32)),
            SessionState.Paused => ("Paused: you have control", Color.FromRgb(0xEF, 0x6C, 0x00)),
            SessionState.Stopped => ("Stopped", Color.FromRgb(0xC6, 0x28, 0x28)),
            _ => ("Idle", Color.FromRgb(0x9E, 0x9E, 0x9E)),
        };

        StatusText.Text = text;
        ReasonText.Text = reason;
        StatusDot.Fill = new SolidColorBrush(color);
        Frame.BorderBrush = state is SessionState.Running or SessionState.Paused ? new SolidColorBrush(color) : Brushes.Transparent;

        var active = state is SessionState.Running or SessionState.Paused;
        StartButton.IsEnabled = !active;
        GoalBox.IsEnabled = !active;
        PauseButton.IsEnabled = active;
        PauseButton.Content = state == SessionState.Paused ? "Resume" : "Pause";
        StopButton.IsEnabled = active;
        _tray.Text = "Skywin: " + text; // NotifyIcon text is limited to 63 characters.
    }

    private void AddActivity(ActionRecord r)
    {
        var line = string.Create(
            CultureInfo.InvariantCulture,
            $"{r.Timestamp:HH:mm:ss}  {r.Kind,-7} {r.Name}{(r.Detail is null ? string.Empty : ": " + r.Detail)}");
        Activity.Items.Add(line);
        while (Activity.Items.Count > MaxActivityRows)
        {
            Activity.Items.RemoveAt(0);
        }

        Activity.ScrollIntoView(line);
    }

    private void OnOpenLogs(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_log.Directory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_log.Directory}\"") { UseShellExecute = true });
    }

    private void OnDeleteLogs(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this, "Delete all Skywin activity logs on this PC?", "Skywin", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes)
        {
            var n = _log.DeleteAll();
            Activity.Items.Clear();
            MessageBox.Show(this, $"Deleted {n} log file(s).", "Skywin");
        }
    }
}
