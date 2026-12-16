using System.IO;
using System.Windows;
using Skywin.Agent;
using Skywin.Core;
using Skywin.Perception;
using Skywin.Safety;

namespace Skywin.App;

/// <summary>Composition root: wires hooks, safety controller, log and UI.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "WPF Application is not IDisposable; fields are disposed in OnExit.")]
public partial class App : Application
{
    private LowLevelInputHook? _hook;
    private SafetyController? _safety;
    private ScreenObserver? _observer;

    private void OnStartup(object sender, StartupEventArgs e)
    {
        var log = new JsonlActionLog(JsonlActionLog.DefaultDirectory);
        _hook = new LowLevelInputHook();

        try
        {
            _hook.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            // Without the hooks there is no kill switch and no takeover detection: refuse to run.
            MessageBox.Show(
                $"Skywin could not watch keyboard and mouse input, so it cannot run safely.\n\n{ex.Message}",
                "Skywin",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        _safety = new SafetyController(_hook, new SendInputReleaser(), log);
        _observer = new ScreenObserver();
        // --settings <path> uses another settings file (tests, portable installs).
        var i = Array.IndexOf(e.Args, "--settings");
        var settingsPath = i >= 0 && i + 1 < e.Args.Length ? Path.GetFullPath(e.Args[i + 1]) : SkywinSettings.DefaultPath;
        MainWindow = new MainWindow(_safety, log, _observer, new AppMemory(AppMemory.DefaultDirectory), SkywinSettings.Load(settingsPath), settingsPath);
        MainWindow.Show();
    }

    private void OnExit(object sender, ExitEventArgs e)
    {
        _safety?.Dispose();
        _observer?.Dispose();
        _hook?.Dispose();
    }
}
