using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Skywin.Core.Models;
using Skywin.Core.Tools;

namespace Skywin.Tasks;

/// <summary>One benchmark task: a throwaway window, a goal in plain words, a success check and an oracle plan.</summary>
internal abstract partial class BenchTask
{
    public abstract string Name { get; }

    public abstract string Goal { get; }

    public Form Form { get; } = new() { Width = 520, Height = 360, StartPosition = FormStartPosition.Manual, Left = 160, Top = 160, TopMost = true };

    /// <summary>True when the task was completed correctly (called on the UI thread).</summary>
    public abstract bool Succeeded();

    /// <summary>The "perfect model": tool calls per turn, chosen from the latest screen text.</summary>
    public abstract IReadOnlyList<Func<string, IEnumerable<ToolCall>>> Oracle { get; }

    protected static ToolCall Call(string name, object args) =>
        new("o" + Guid.NewGuid().ToString("N")[..6], name, JsonSerializer.SerializeToElement(args));

    protected static int Id(string screen, string role, string name)
    {
        var m = new Regex($"#(\\d+) {Regex.Escape(role)} \"{Regex.Escape(name)}\"").Match(screen);
        return m.Success ? int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : throw new InvalidOperationException($"{role} \"{name}\" not on screen");
    }

    protected static T Add<T>(Form f, T c, int x, int y, int w = 200)
        where T : Control
    {
        c.Left = x;
        c.Top = y;
        c.Width = w;
        f.Controls.Add(c);
        return c;
    }

    public static IReadOnlyList<string> Names { get; } = ["form-fill", "list-pick", "slow-download", "type-and-save", "mouse-click"];

    /// <summary>Creates a task (and its window): call on the UI thread.</summary>
    public static BenchTask Create(string name) => name switch
    {
        "form-fill" => new FormFill(),
        "list-pick" => new ListPick(),
        "slow-download" => new SlowDownload(),
        "type-and-save" => new TypeAndSave(),
        "mouse-click" => new MouseClick(),
        _ => throw new ArgumentException($"unknown task {name}", nameof(name)),
    };

    private sealed class FormFill : BenchTask
    {
        private readonly TextBox _name, _email;
        private readonly CheckBox _sub;
        private bool _submitted;

        public FormFill()
        {
            Form.Text = "Sign-up form";
            Add(Form, new Label { Text = "Full name" }, 20, 20, 100);
            _name = Add(Form, new TextBox { AccessibleName = "Full name" }, 130, 18);
            Add(Form, new Label { Text = "Email" }, 20, 60, 100);
            _email = Add(Form, new TextBox { AccessibleName = "Email" }, 130, 58);
            _sub = Add(Form, new CheckBox { Text = "Subscribe to news", Checked = true }, 130, 100);
            var submit = Add(Form, new Button { Text = "Submit" }, 130, 140, 100);
            submit.Click += (_, _) => _submitted = true;
        }

        public override string Name => "form-fill";

        public override string Goal => "Fill in the sign-up form: name Ada Lovelace, email ada@example.com, untick the news subscription, then submit it.";

        public override bool Succeeded() => _submitted && _name.Text == "Ada Lovelace" && _email.Text == "ada@example.com" && !_sub.Checked;

        public override IReadOnlyList<Func<string, IEnumerable<ToolCall>>> Oracle =>
        [
            s => [Call(ToolCatalog.SetValue, new { id = Id(s, "edit", "Full name"), text = "Ada Lovelace" }), Call(ToolCatalog.SetValue, new { id = Id(s, "edit", "Email"), text = "ada@example.com" }), Call(ToolCatalog.Toggle, new { id = Id(s, "checkbox", "Subscribe to news") }), Call(ToolCatalog.Invoke, new { id = Id(s, "button", "Submit") })],
            _ => [Call(ToolCatalog.Done, new { summary = "Submitted." })],
        ];
    }

    private sealed class ListPick : BenchTask
    {
        private readonly ListBox _list;
        private bool _ok;

        public ListPick()
        {
            Form.Text = "Pick a colour";
            _list = Add(Form, new ListBox { AccessibleName = "Colours", Height = 120 }, 20, 20);
            _list.Items.AddRange(["Red", "Green", "Blue", "Yellow"]);
            var ok = Add(Form, new Button { Text = "OK" }, 240, 20, 100);
            ok.Click += (_, _) => _ok = true;
        }

        public override string Name => "list-pick";

        public override string Goal => "Choose Blue in the colour list and press OK.";

        public override bool Succeeded() => _ok && (string?)_list.SelectedItem == "Blue";

        public override IReadOnlyList<Func<string, IEnumerable<ToolCall>>> Oracle =>
        [
            s => [Call(ToolCatalog.Select, new { id = Id(s, "listitem", "Blue") }), Call(ToolCatalog.Invoke, new { id = Id(s, "button", "OK") })],
            _ => [Call(ToolCatalog.Done, new { summary = "Picked Blue." })],
        ];
    }

    private sealed class SlowDownload : BenchTask
    {
        private bool _opened;

        public SlowDownload()
        {
            Form.Text = "Downloader";
            var status = Add(Form, new Label { Text = "Ready" }, 20, 60, 300);
            var start = Add(Form, new Button { Text = "Start download" }, 20, 20, 140);
            var open = Add(Form, new Button { Text = "Open file", Enabled = false }, 180, 20, 120);
            var timer = new System.Windows.Forms.Timer { Interval = 1500 };
            start.Click += (_, _) =>
            {
                status.Text = "Downloading…";
                timer.Start();
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                status.Text = "Download complete";
                open.Enabled = true;
            };
            open.Click += (_, _) => _opened = true;
        }

        public override string Name => "slow-download";

        public override string Goal => "Start the download, wait until it has finished, then open the file.";

        public override bool Succeeded() => _opened;

        public override IReadOnlyList<Func<string, IEnumerable<ToolCall>>> Oracle =>
        [
            s => [Call(ToolCatalog.Invoke, new { id = Id(s, "button", "Start download") }), Call(ToolCatalog.Wait, new { until_text = "Download complete", seconds = 10 })],
            s => [Call(ToolCatalog.Invoke, new { id = Id(s, "button", "Open file") })],
            _ => [Call(ToolCatalog.Done, new { summary = "Opened." })],
        ];
    }

    private sealed class TypeAndSave : BenchTask
    {
        private const string Text = "Meeting moved to Friday.";
        private readonly TextBox _notes;
        private string? _saved;

        public TypeAndSave()
        {
            Form.Text = "Notes";
            Form.KeyPreview = true;
            _notes = Add(Form, new TextBox { AccessibleName = "Notes", Multiline = true, Height = 200 }, 20, 20, 460);
            Form.KeyDown += (_, e) =>
            {
                if (e.Control && e.KeyCode == Keys.S)
                {
                    _saved = _notes.Text;
                    Form.Text = "Notes (saved)";
                    e.SuppressKeyPress = true;
                }
            };
        }

        public override string Name => "type-and-save";

        public override string Goal => $"Type \"{Text}\" into the notes and save with Ctrl+S.";

        // Spoken requests carry no capitals or full stops, so compare words, not punctuation.
        public override bool Succeeded() => _saved is not null && Normal(_saved) == Normal(Text);

        private static string Normal(string s) => s.Trim().TrimEnd('.', '!').ToLowerInvariant();

        public override IReadOnlyList<Func<string, IEnumerable<ToolCall>>> Oracle =>
        [
            s => [Call(ToolCatalog.TypeText, new { id = Id(s, "edit", "Notes"), text = Text }), Call(ToolCatalog.PressKeys, new { keys = "ctrl+s" })],
            _ => [Call(ToolCatalog.Done, new { summary = "Saved." })],
        ];
    }

    private sealed class MouseClick : BenchTask
    {
        private int _clicks;

        public MouseClick()
        {
            Form.Text = "Clicker";
            var b = Add(Form, new Button { Text = "Press me" }, 300, 220, 120);
            b.Click += (_, _) => _clicks++;
        }

        public override string Name => "mouse-click";

        public override string Goal => "Click the Press me button with the mouse, once.";

        public override bool Succeeded() => _clicks == 1;

        public override IReadOnlyList<Func<string, IEnumerable<ToolCall>>> Oracle =>
        [
            s => [Call(ToolCatalog.Click, new { id = Id(s, "button", "Press me") })],
            _ => [Call(ToolCatalog.Done, new { summary = "Clicked." })],
        ];
    }
}
