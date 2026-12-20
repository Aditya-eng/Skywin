using System.Text.Json;
using System.Text.Json.Nodes;
using Skywin.Core.Models;

namespace Skywin.Core.Tools;

/// <summary>
/// Every tool the model can call, in one place. Changing a tool here changes what the model
/// sees: note it in docs/progress.md.
/// </summary>
public static class ToolCatalog
{
    // Acting tools (go through the safety gate and risk policy).
    public const string Click = "click";
    public const string ClickText = "click_text";
    public const string TypeText = "type_text";
    public const string PressKeys = "press_keys";
    public const string Scroll = "scroll";
    public const string Drag = "drag";
    public const string Invoke = "invoke";
    public const string SetValue = "set_value";
    public const string Toggle = "toggle";
    public const string Select = "select";
    public const string Expand = "expand";
    public const string Collapse = "collapse";
    public const string FocusWindow = "focus_window";
    public const string CloseWindow = "close_window";
    public const string Launch = "launch";
    public const string Open = "open";

    // Perception and control tools (no side effects on the user's apps).
    public const string Look = "look";
    public const string FindText = "find_text";

    /// <summary>Count a word in the window's whole text (or one section of it).</summary>
    public const string CountText = "count_text";

    /// <summary>Read the window's whole text (or one section), off-screen parts included.</summary>
    public const string ReadText = "read_text";

    /// <summary>The user's bookmarks in the browser being used.</summary>
    public const string ListBookmarks = "list_bookmarks";
    public const string ListWindows = "list_windows";
    public const string Wait = "wait";
    public const string Annotate = "annotate";
    public const string ClearAnnotations = "clear_annotations";

    /// <summary>Show text on screen in a closable card (answers, notes, lists the user should read).</summary>
    public const string ShowText = "show_text";

    /// <summary>The task's step-by-step plan: mark the step being started, or replace the plan.</summary>
    public const string Plan = "plan";
    public const string Say = "say";
    public const string Remember = "remember";
    public const string AskUser = "ask_user";
    public const string Done = "done";

    /// <summary>Tools that change something in the user's apps.</summary>
    public static readonly IReadOnlySet<string> Acting = new HashSet<string>(StringComparer.Ordinal)
    {
        Click, ClickText, TypeText, PressKeys, Scroll, Drag, Invoke, SetValue, Toggle, Select, Expand, Collapse,
        FocusWindow, CloseWindow, Launch, Open,
    };

    /// <summary>Tools allowed in teaching mode (point and explain, never act).</summary>
    public static readonly IReadOnlySet<string> TeachingSafe = new HashSet<string>(StringComparer.Ordinal)
    {
        Look, FindText, CountText, ReadText, ListBookmarks, ListWindows, Wait, Annotate, ClearAnnotations, ShowText, Plan, Say, AskUser, Done, Remember,
    };

    /// <summary>All tool definitions, in a fixed order (keeps the prompt cache stable).</summary>
    public static IReadOnlyList<ToolSpec> All { get; } =
    [
        T(Click, "Click an element by id (preferred) or a screen point. Prefer invoke/toggle/select for buttons, checkboxes and list items when they work.",
            P(("id", Int("Element id from the screen, e.g. 12 for #12")), ("x", Int("Screen x in pixels, only if there is no id")), ("y", Int("Screen y in pixels")),
              ("button", Enum("Mouse button", "left", "right", "middle")), ("double", Bool("Double-click"))), []),
        T(ClickText, "Click something by the words on it, the way a person scans the screen: a profile, button, link, tab, menu entry, file or contact. Searches every visible window (front first) and the pixels, and clicks the best visible match (the card or button the label belongs to). If several things match equally it does not guess: it lists them, so ask the user or narrow it with near. Use this whenever you can name what to click.",
            P(("text", Str("The words shown on it, or what the user called it, e.g. \"SAM WORK\", \"Compose\", \"Downloads\"")),
              ("near", Str("Optional: other text close to the right one, to pick among several matches (e.g. the email under a profile name)")),
              ("button", Enum("Mouse button", "left", "right")), ("double", Bool("Double-click (open a file)"))), ["text"]),
        T(TypeText, "Type text at the keyboard focus. Give id to focus that element first. Use \\n for Enter only when you mean it.",
            P(("text", Str("Text to type")), ("id", Int("Element to focus first")), ("submit", Bool("Press Enter afterwards"))), ["text"]),
        T(PressKeys, "Press a key or chord, e.g. \"ctrl+s\", \"alt+f4\", \"enter\", \"ctrl+shift+t\", \"pagedown\".",
            P(("keys", Str("Chord: modifiers and one key joined by +")), ("repeat", Int("Times to press, default 1"))), ["keys"]),
        T(Scroll, "Scroll the mouse wheel over an element or point.",
            P(("id", Int("Element to scroll over")), ("x", Int("Screen x")), ("y", Int("Screen y")),
              ("direction", Enum("Direction", "up", "down", "left", "right")), ("amount", Int("Wheel notches, default 3"))), ["direction"]),
        T(Drag, "Drag from one element or point to another with the left button.",
            P(("from_id", Int("Start element")), ("from_x", Int("Start x")), ("from_y", Int("Start y")),
              ("to_id", Int("End element")), ("to_x", Int("End x")), ("to_y", Int("End y"))), []),
        T(Invoke, "Press a button, link or menu item directly (no mouse). Fast and reliable.", P(("id", Int("Element id"))), ["id"]),
        T(SetValue, "Replace the whole text of an edit box directly (no typing).", P(("id", Int("Element id")), ("text", Str("New value"))), ["id", "text"]),
        T(Toggle, "Flip a checkbox or toggle switch.", P(("id", Int("Element id"))), ["id"]),
        T(Select, "Select a list item, tab or radio button.", P(("id", Int("Element id"))), ["id"]),
        T(Expand, "Expand a combo box, tree item or menu.", P(("id", Int("Element id"))), ["id"]),
        T(Collapse, "Collapse a combo box, tree item or menu.", P(("id", Int("Element id"))), ["id"]),
        T(FocusWindow, "Bring a window to the front. Matches title or app name (case-insensitive substring).", P(("query", Str("Part of the title or app name"))), ["query"]),
        T(CloseWindow, "Close the current window (the app may ask to save).", P(("query", Str("Optional: which window; default the current one"))), []),
        T(Launch, "Start an app by name, e.g. \"notepad\", \"calc\", \"chrome\", \"ms-settings:\". Use exactly the app the user named. For a browser: url opens that page in a new window of it (fastest way to a site: \"youtube.com\", \"youtube.com/@channel/videos\" for a channel's newest videos), profile opens it in that profile (no profile picker), private opens a private/incognito window.",
            P(("app", Str("App name or shell URI")), ("url", Str("Browsers only: a web address to open")), ("profile", Str("Browsers only, and only if the user named one: its name, the account's name or email")), ("private", Bool("Browsers only: a private / incognito window"))), ["app"]),
        T(Open, "Open a file, folder or web URL with its default app.", P(("target", Str("Path or URL"))), ["target"]),
        T(FindText, "Find where some text is visible on screen (every window, and the pixels) without clicking. Returns the matches with their app, role, position and #id when in the current window.",
            P(("text", Str("Text to look for"))), ["text"]),
        T(CountText, "Count exactly how often a word occurs in the current window's whole text, including parts scrolled off screen; never count by reading yourself or with the browser's find bar (ctrl+f counts the whole page). within narrows it to one section by its title, e.g. a video's transcript: on YouTube expand the description (\"...more\"), click \"Show transcript\", then count_text with within \"Transcript\".",
            P(("text", Str("The word to count")), ("within", Str("Optional: title of the section to count in, e.g. \"Transcript\", \"Comments\""))), ["text"]),
        T(ReadText, "Read the current window's whole text, including parts scrolled off screen (an article, a transcript, a long list). within narrows it to one section by its title.",
            P(("within", Str("Optional: title of the section, e.g. \"Transcript\"")), ("max_chars", Num("Optional: most characters to return (default 6000)"))), []),
        T(ListBookmarks, "List the user's bookmarks (folder, name, address) in the browser being used, or in browser. Only when the user asks about their bookmarks. More than 30 come back as a random sample.",
            P(("browser", Str("Optional: chrome, msedge, brave or vivaldi"))), []),
        T(Look, "Get a screenshot of the current window with element ids drawn on it. Use when the text view is not enough.", P(), []),
        T(ListWindows, "List open windows (app and title).", P(), []),
        T(Wait, "Wait for the screen to change, or with until_text until some element's text or value contains it (page loaded, dialog shown, download finished). Returns what changed. Never sleeps blindly.", P(("seconds", Num("Seconds to wait at most (max 30; default 2, or 10 with until_text)")), ("until_text", Str("Optional: stop as soon as an element on screen contains this text (case-insensitive)"))), []),
        T(Annotate, "Draw on screen for the user without acting, to teach or point things out. Shapes: circle or box around an element or region, highlight (tinted box), arrow pointing at a target (or from one point to another with to_*), line between two points, label (text only), step (numbered badge; put the number in text).",
            P(("shape", Enum("Shape", "circle", "box", "highlight", "arrow", "line", "label", "step")), ("id", Int("Element to mark")), ("x", Int("Screen x")), ("y", Int("Screen y")),
              ("width", Int("Region width, with x and y (box, highlight, circle)")), ("height", Int("Region height")),
              ("to_id", Int("arrow/line: element to point at")), ("to_x", Int("arrow/line: end x")), ("to_y", Int("arrow/line: end y")),
              ("color", Enum("Colour, default pink", "pink", "blue", "green", "orange", "red", "yellow", "purple")),
              ("text", Str("Short label shown next to the mark"))), ["shape"]),
        T(ClearAnnotations, "Remove all drawings and on-screen text from the screen.", P(), []),
        T(ShowText, "Show text on screen in a card the user can read, copy and close (×): an answer, a result, a list, a note, instructions. Use it whenever the user should read something, or asks you to write/show it on screen. One card at a time; a new one replaces it. If the user asks for other colours, pass text_color and background (names like white, black, yellow, navy, or #RRGGBB).",
            P(("text", Str("The text to show (keep it short; line breaks allowed)")),
              ("position", Enum("Where: top (default), center, bottom or corner", "top", "center", "bottom", "corner")),
              ("id", Int("Optional: element to show it next to")),
              ("text_color", Str("Optional text colour")), ("background", Str("Optional background colour"))), ["text"]),
        T(Plan, "Your step-by-step plan for this task (you get one before you start). When you move on to another step, call plan with its number once, in the same turn as that step's first action. When the screen isn't what the plan expected or a step failed twice, call plan with steps: a new list for a different route (and step 1, or the step you are on). Never try things at random off the plan.",
            P(("step", Int("The plan step you are starting now (1 = the first)")),
              ("steps", StrList("Optional: new short steps, in order, that replace the plan"))), ["step"]),
        T(Say, "Tell the user a short sentence: it is shown on screen (and spoken only if the user turned on spoken replies). Keep it brief.", P(("text", Str("What to say"))), ["text"]),
        T(Remember, "Save a short, reusable note about the current app (e.g. where a setting lives) for future sessions. Never store personal data.",
            P(("note", Str("The note"))), ["note"]),
        T(AskUser, "Ask the user a question and wait for the answer. Use when the request is ambiguous or you need information only they have.",
            P(("question", Str("The question"))), ["question"]),
        T(Done, "Finish: the task is complete or cannot be done. Summarise what you did in one or two sentences.",
            P(("summary", Str("What was done")), ("success", Bool("Whether the task succeeded"))), ["summary"]),
    ];

    private static ToolSpec T(string name, string description, JsonObject properties, string[] required)
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()),
            ["additionalProperties"] = false,
        };
        return new ToolSpec(name, description, JsonSerializer.SerializeToElement(schema));
    }

    private static JsonObject P(params (string Name, JsonObject Schema)[] props)
    {
        var o = new JsonObject();
        foreach (var (name, schema) in props)
        {
            o[name] = schema;
        }

        return o;
    }

    private static JsonObject Int(string d) => new() { ["type"] = "integer", ["description"] = d };

    private static JsonObject Num(string d) => new() { ["type"] = "number", ["description"] = d };

    private static JsonObject Str(string d) => new() { ["type"] = "string", ["description"] = d };

    private static JsonObject StrList(string d) => new() { ["type"] = "array", ["description"] = d, ["items"] = new JsonObject { ["type"] = "string" } };

    private static JsonObject Bool(string d) => new() { ["type"] = "boolean", ["description"] = d };

    private static JsonObject Enum(string d, params string[] values) =>
        new() { ["type"] = "string", ["description"] = d, ["enum"] = new JsonArray(values.Select(v => (JsonNode)v).ToArray()) };
}
