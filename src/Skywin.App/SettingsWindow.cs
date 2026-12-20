using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Skywin.Agent;
using Skywin.Core;
using Skywin.Providers;
using Skywin.Voice;

namespace Skywin.App;

/// <summary>Settings: provider, model, key (stored in Windows Credential Manager), modes and app lists.</summary>
internal sealed class SettingsWindow : Window
{
    private readonly ComboBox _provider = Combo("anthropic", "openai-compatible");
    private readonly TextBox _model = new();
    private readonly TextBox _baseUrl = new();
    private readonly ComboBox _effort = Combo("low", "medium", "high", "xhigh", "max");
    private readonly PasswordBox _key = new();
    private readonly TextBlock _keyState = new() { FontSize = 11, Foreground = Brushes.Gray };
    private readonly CheckBox _images = new() { Content = "Send screenshots when the text view is not enough" };
    private readonly CheckBox _dryRun = new() { Content = "Dry run: show what would happen, never act" };
    private readonly CheckBox _teaching = new() { Content = "Teaching mode: point and explain instead of acting" };
    private readonly ComboBox _speed = Combo("deliberate", "balanced", "fast");
    private readonly TextBox _custom = MultiLine();
    private readonly CheckBox _screenReplies = new() { Content = "Show replies and answers on screen (close them with ×)" };
    private readonly CheckBox _planFirst = new() { Content = "Plan the steps before acting (keeps the agent on track)" };
    private readonly CheckBox _showPlan = new() { Content = "Show the plan on screen while working" };
    private readonly CheckBox _recordOverlay = new() { Content = "Show Skywin's overlay in screen recordings (OBS, Game Bar, Snipping Tool)" };
    private readonly CheckBox _voiceOn = new() { Content = "Voice input (Ctrl+Alt+Space or the Talk button)" };
    private readonly CheckBox _speak = new() { Content = "Speak replies out loud (off: replies are only shown as text)" };
    private readonly ComboBox _whisper = Combo("tiny.en", "base.en", "small.en");
    private readonly ComboBox _speechEngine = Combo("auto", "gemini", "windows", "whisper");
    private readonly TextBox _reviewTimeout = new();
    private readonly TextBox _screenRead = new();
    private readonly ComboBox _liveModel = new() { IsEditable = true };
    private readonly PasswordBox _geminiKey = new();
    private readonly TextBlock _geminiState = new() { FontSize = 11, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox _autoMinimize = new() { Content = "Minimise this panel when I switch to another window (and when it is in Skywin's way)" };
    private readonly CheckBox _echoGuard = new() { Content = "Mute the mic while Skywin talks (turn off with headphones to interrupt by voice)" };
    private readonly TextBox _blocked = MultiLine();
    private readonly TextBox _review = MultiLine();
    private readonly SkywinSettings _original;
    private readonly ComboBox _local = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _localState = new() { FontSize = 11, Foreground = Brushes.Gray, TextWrapping = TextWrapping.Wrap };

    public SettingsWindow(Window owner, SkywinSettings settings)
    {
        _original = settings;
        Title = "Skywin settings";
        Owner = owner;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;

        _provider.SelectedItem = settings.Provider;
        _model.Text = settings.Model;
        _baseUrl.Text = settings.BaseUrl ?? string.Empty;
        _effort.SelectedItem = settings.Effort;
        _images.IsChecked = settings.Images;
        _dryRun.IsChecked = settings.DryRun;
        _teaching.IsChecked = settings.Teaching;
        _speed.SelectedItem = settings.EffectiveActionSpeed;
        _custom.Text = settings.CustomInstructions;
        _custom.MinHeight = 60;
        _screenReplies.IsChecked = settings.ScreenReplies;
        _planFirst.IsChecked = settings.PlanFirst;
        _showPlan.IsChecked = settings.ShowPlan;
        _recordOverlay.IsChecked = settings.RecordOverlay;
        _voiceOn.IsChecked = settings.Voice;
        _speak.IsChecked = settings.SpeakReplies;
        _whisper.SelectedItem = settings.WhisperModel;
        _speechEngine.SelectedItem = SpeechEngines.Names.Contains(settings.SpeechEngine) ? settings.SpeechEngine : "auto";
        _reviewTimeout.Text = settings.ReviewTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        _screenRead.Text = settings.ScreenReadSeconds.ToString(CultureInfo.InvariantCulture);
        _blocked.Text = string.Join(Environment.NewLine, settings.BlockedApps);
        _review.Text = string.Join(Environment.NewLine, settings.ReviewApps);
        foreach (var m in new[] { "gemini-3.8-live", "gemini-4-live", "gemini-3.1-flash-live-preview", "gemini-2.5-flash-native-audio-latest" })
        {
            _liveModel.Items.Add(m);
        }

        _liveModel.Text = settings.LiveModel;
        _echoGuard.IsChecked = settings.LiveEchoGuard;
        _autoMinimize.IsChecked = settings.AutoMinimize;
        _geminiState.Text = ProviderFactory.GeminiKey(settings) is { Length: > 0 }
            ? "A Gemini key is available (Credential Manager, GEMINI_API_KEY, or your Gemini provider key)."
            : "No Gemini key yet: get one at aistudio.google.com and paste it here.";
        _provider.SelectionChanged += (_, _) => ShowKeyState();
        ShowKeyState();

        var save = new Button { Content = "Save", Padding = new Thickness(18, 6, 18, 6), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(18, 6, 18, 6), IsCancel = true };
        save.Click += (_, _) => OnSave();

        var panel = new StackPanel { Margin = new Thickness(16) };
        void Add(string label, UIElement control)
        {
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 2) });
            panel.Children.Add(control);
        }

        Add("Model provider", _provider);
        Add("Model", _model);
        Add("Base URL (OpenAI-compatible only, e.g. http://localhost:11434/v1)", _baseUrl);
        var detect = new Button { Content = "Find local models (Ollama, LM Studio, llama.cpp)", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        detect.Click += async (_, _) => await DetectAsync(detect);
        _local.SelectionChanged += (_, _) =>
        {
            if (_local.SelectedItem is ComboBoxItem { Tag: LocalModel m })
            {
                _provider.SelectedItem = "openai-compatible";
                _baseUrl.Text = m.BaseUrl.ToString().TrimEnd('/');
                _model.Text = m.Model;
            }
        };
        panel.Children.Add(detect);
        panel.Children.Add(_local);
        panel.Children.Add(_localState);
        Add("Effort (Anthropic)", _effort);
        Add("API key (leave empty to keep the stored one)", _key);
        panel.Children.Add(_keyState);
        panel.Children.Add(Spaced(_images));
        panel.Children.Add(Spaced(_dryRun));
        panel.Children.Add(Spaced(_teaching));
        Add("Action speed (deliberate: easy to follow; fast: no pauses)", _speed);
        panel.Children.Add(Spaced(_screenReplies));
        panel.Children.Add(Spaced(_planFirst));
        panel.Children.Add(Spaced(_showPlan));
        panel.Children.Add(Spaced(_recordOverlay));
        Add("Custom instructions: preferences for every task (e.g. \"save files to Documents\\Work\", \"use Brave\")", _custom);
        panel.Children.Add(Spaced(_autoMinimize));
        panel.Children.Add(Spaced(_voiceOn));
        panel.Children.Add(Spaced(_speak));
        Add("Speech recognition for Talk: auto (Gemini if you have a key: no download, any language), gemini, windows (built in, offline, less accurate) or whisper (offline, one-time download)", _speechEngine);
        Add("Whisper model, only for whisper (bigger is more accurate and slower; downloaded once from Hugging Face)", _whisper);
        panel.Children.Add(new TextBlock { Text = "Live mode (Gemini Live: talks back, acts while you speak)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 0) });
        Add("Live model", _liveModel);
        Add("Gemini API key (leave empty to keep the stored one)", _geminiKey);
        panel.Children.Add(_geminiState);
        panel.Children.Add(Spaced(_echoGuard));
        Add("Seconds to wait on a review prompt before denying", _reviewTimeout);
        Add("Longest wait for a slow app to describe its screen, in seconds (then a screenshot is used)", _screenRead);
        Add("Blocked apps (one process name per line)", _blocked);
        Add("Apps where every action needs your OK", _review);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        row.Children.Add(save);
        row.Children.Add(cancel);
        panel.Children.Add(row);
        Content = new ScrollViewer { Content = panel, MaxHeight = SystemParameters.WorkArea.Height - 80, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    /// <summary>The saved settings, when the user pressed Save.</summary>
    public SkywinSettings? Result { get; private set; }

    private async Task DetectAsync(Button button)
    {
        button.IsEnabled = false;
        _localState.Text = "Looking on this PC…";
        try
        {
            using var http = new System.Net.Http.HttpClient();
            var found = await LocalModels.DetectAsync(http, default);
            _local.Items.Clear();
            foreach (var m in found)
            {
                _local.Items.Add(new ComboBoxItem { Content = $"{m.Server} · {m.Model}", Tag = m });
            }

            _local.Visibility = found.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _localState.Text = found.Count > 0
                ? $"Found {found.Count} model(s). Pick one. Vision models (e.g. Qwen-VL) can also use screenshots; small models may struggle with long tasks."
                : "No local model server found on the usual ports. Start Ollama or LM Studio, or enter a base URL.";
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private void ShowKeyState()
    {
        var provider = (string)_provider.SelectedItem;
        var stored = CredentialStore.Read(CredentialStore.TargetFor(provider)) is { Length: > 0 };
        _keyState.Text = stored
            ? "A key is stored in Windows Credential Manager."
            : provider == "anthropic"
                ? "No key stored: Skywin will use ANTHROPIC_API_KEY or an `ant auth login` sign-in."
                : _baseUrl.Text.Contains("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase)
                    ? "Gemini: paste a free key from aistudio.google.com here or in the Live mode box below (one key serves both)."
                    : "No key stored: Skywin will use OPENAI_API_KEY, or none (fine for Ollama / LM Studio).";
    }

    private void OnSave()
    {
        var provider = (string)_provider.SelectedItem;
        if (_key.Password.Length > 0)
        {
            CredentialStore.Write(CredentialStore.TargetFor(provider), _key.Password.Trim());
        }

        if (_geminiKey.Password.Length > 0)
        {
            CredentialStore.Write(ProviderFactory.GeminiTarget, _geminiKey.Password.Trim());
        }

        static IReadOnlyList<string> Lines(TextBox t) =>
            t.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        Result = _original with
        {
            Provider = provider,
            Model = string.IsNullOrWhiteSpace(_model.Text) ? new SkywinSettings().Model : _model.Text.Trim(),
            BaseUrl = string.IsNullOrWhiteSpace(_baseUrl.Text) ? null : _baseUrl.Text.Trim(),
            Effort = (string)_effort.SelectedItem,
            Images = _images.IsChecked == true,
            DryRun = _dryRun.IsChecked == true,
            Teaching = _teaching.IsChecked == true,
            ActionSpeed = (string)_speed.SelectedItem,
            CustomInstructions = _custom.Text.Trim(),
            ScreenReplies = _screenReplies.IsChecked == true,
            PlanFirst = _planFirst.IsChecked == true,
            ShowPlan = _showPlan.IsChecked == true,
            RecordOverlay = _recordOverlay.IsChecked == true,
            Voice = _voiceOn.IsChecked == true,
            SpeakReplies = _speak.IsChecked == true,
            WhisperModel = (string)_whisper.SelectedItem,
            SpeechEngine = (string)_speechEngine.SelectedItem,
            ScreenReadSeconds = int.TryParse(_screenRead.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sr) ? Math.Clamp(sr, 5, 600) : 60,
            ReviewTimeoutSeconds = int.TryParse(_reviewTimeout.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) ? Math.Clamp(t, 5, 300) : 30,
            BlockedApps = Lines(_blocked),
            ReviewApps = Lines(_review),
            LiveModel = string.IsNullOrWhiteSpace(_liveModel.Text) ? new SkywinSettings().LiveModel : _liveModel.Text.Trim(),
            LiveEchoGuard = _echoGuard.IsChecked == true,
            AutoMinimize = _autoMinimize.IsChecked == true,
        };
        DialogResult = true;
    }

    private static ComboBox Combo(params string[] items)
    {
        var c = new ComboBox();
        foreach (var i in items)
        {
            c.Items.Add(i);
        }

        c.SelectedIndex = 0;
        return c;
    }

    private static TextBox MultiLine() => new() { AcceptsReturn = true, Height = 70, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.NoWrap };

    private static CheckBox Spaced(CheckBox c)
    {
        c.Margin = new Thickness(0, 8, 0, 0);
        return c;
    }
}
