using System.Text;
using Skywin.Actuation;
using Skywin.Perception.Windows;

namespace Skywin.Agent;

/// <summary>
/// What a person sitting at the PC already knows before starting: which windows are open and
/// which browsers there are (and which is the default, and which one they asked for). Given to
/// the model at the start of a task so it doesn't guess ("msedge") or work in the wrong window.
/// Window titles come from apps: they sit inside the desktop tag and are treated as data.
/// </summary>
public static class DesktopContext
{
    /// <summary>A short block for the first message.</summary>
    public static string Describe(Browser? asked)
    {
        var sb = new StringBuilder("<desktop>\nOpen windows, front first:\n");
        var windows = WindowList.Visible();
        foreach (var w in windows.Take(8))
        {
            var title = w.Title.Length <= 60 ? w.Title : w.Title[..60] + "…";
            sb.Append("- ").Append(w.ProcessName).Append(": \"").Append(title.Replace("\"", "'", StringComparison.Ordinal)).Append("\"\n");
        }

        if (windows.Count == 0)
        {
            sb.Append("(none)\n");
        }

        var installed = Browsers.Installed();
        var fallback = Browsers.Default();
        sb.Append("Browsers installed: ").Append(installed.Count == 0 ? "none found" : string.Join(", ", installed.Select(b => b.Key)));
        sb.Append(fallback is null ? "\n" : $" (default: {fallback.Key})\n");
        if (asked is not null)
        {
            sb.Append("The user asked for ").Append(asked.Name).Append(": use ").Append(asked.Key).Append(" (launch it; web addresses open in it).\n");
        }

        return sb.Append("</desktop>\n").ToString();
    }
}
