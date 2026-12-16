namespace Skywin.Perception.Uia;

/// <summary>Maps UIA control type ids (UIA_*ControlTypeId) to short role names.</summary>
public static class ControlTypes
{
    private static readonly string[] Names =
    [
        "button", "calendar", "checkbox", "combobox", "edit", "link", "image", "listitem", "list", "menu",
        "menubar", "menuitem", "progressbar", "radio", "scrollbar", "slider", "spinner", "statusbar", "tablist", "tab",
        "text", "toolbar", "tooltip", "tree", "treeitem", "custom", "group", "thumb", "grid", "dataitem",
        "document", "splitbutton", "window", "pane", "header", "headeritem", "table", "titlebar", "separator", "semanticzoom",
        "appbar",
    ];

    /// <summary>First control type id (UIA_ButtonControlTypeId).</summary>
    public const int First = 50000;

    /// <summary>Returns the role name for a control type id, or <c>element</c> when unknown.</summary>
    public static string RoleName(int controlTypeId)
    {
        var i = controlTypeId - First;
        return i >= 0 && i < Names.Length ? Names[i] : "element";
    }

    /// <summary>
    /// Roles dropped with their whole subtree. The title bar's system menu and
    /// minimise/maximise/close buttons are covered by dedicated window tools instead.
    /// </summary>
    internal static bool IsNoise(string role) => role is "separator" or "thumb" or "titlebar";

    /// <summary>Layout containers we hide when they have no name; their children move up a level.</summary>
    internal static bool IsTransparentContainer(string role) => role is "pane" or "group" or "custom" or "element";
}
