using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Skywin.Core;

namespace Skywin.App;

/// <summary>Small topmost prompts built in code: ask_user. (Review prompts are Skywin.Overlay.ConfirmPrompt.)</summary>
internal static class Dialogs
{
    private static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(0xEF, 0x6C, 0x00));

    /// <summary>Asks the user a question. Null when dismissed or cancelled.</summary>
    public static Task<string?> AskAsync(Window owner, string question, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = Shell(owner, "Skywin has a question");
        var answer = new TextBox { Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 10, 0, 0), AcceptsReturn = false };
        var send = new Button { Content = "Answer", Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var skip = new Button { Content = "Skip", Padding = new Thickness(18, 6, 18, 6), IsCancel = true };

        void Finish(string? text)
        {
            if (tcs.TrySetResult(text))
            {
                window.Close();
            }
        }

        send.Click += (_, _) => Finish(string.IsNullOrWhiteSpace(answer.Text) ? null : answer.Text.Trim());
        skip.Click += (_, _) => Finish(null);
        window.Closed += (_, _) => Finish(null);
        var reg = ct.Register(() => window.Dispatcher.BeginInvoke(() => Finish(null)));
        _ = tcs.Task.ContinueWith(_ => reg.Dispose(), TaskScheduler.Default);

        window.Content = Body(
            new TextBlock { Text = question, FontSize = 14, TextWrapping = TextWrapping.Wrap },
            answer,
            Buttons(send, skip));
        window.Show();
        window.Activate();
        answer.Focus();
        Keyboard.Focus(answer);
        return tcs.Task;
    }

    private static Window Shell(Window owner, string title) => new()
    {
        Title = title,
        // A minimised owner would hide the prompt with it.
        Owner = owner.IsVisible && owner.WindowState != WindowState.Minimized ? owner : null,
        Width = 420,
        SizeToContent = SizeToContent.Height,
        ResizeMode = ResizeMode.NoResize,
        Topmost = true,
        ShowInTaskbar = true,
        WindowStartupLocation = WindowStartupLocation.CenterScreen,
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
        FontSize = 13,
        BorderBrush = Accent,
        BorderThickness = new Thickness(3),
    };

    private static StackPanel Body(params UIElement[] children)
    {
        var panel = new StackPanel { Margin = new Thickness(16) };
        foreach (var c in children)
        {
            panel.Children.Add(c);
        }

        return panel;
    }

    private static StackPanel Buttons(params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        foreach (var b in buttons)
        {
            row.Children.Add(b);
        }

        return row;
    }
}
