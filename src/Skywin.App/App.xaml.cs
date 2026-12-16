using System.Windows;
using Skywin.Core;
using Skywin.Safety;

namespace Skywin.App;

/// <summary>Composition root: wires hooks, safety controller, log and UI.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "WPF Application is not IDisposable; fields are disposed in OnExit.")]
public partial class App : Application
{
    private LowLevelInputHook? _hook;
    private SafetyController? _safety;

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
        MainWindow = new MainWindow(_safety, log);
        MainWindow.Show();
    }

    private void OnExit(object sender, ExitEventArgs e)
    {
        _safety?.Dispose();
        _hook?.Dispose();
    }
}
