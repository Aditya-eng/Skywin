using Interop.UIAutomationClient;

namespace Skywin.Perception.Uia;

/// <summary>
/// Acts on elements through UIA control patterns: no mouse movement, works on background
/// windows, and is far more reliable than clicking coordinates. Each method returns null on
/// success or a short reason the model can act on.
/// </summary>
public sealed class UiaElementActions(UiaTreeReader reader)
{
    private const int InvokePattern = 10000;
    private const int ValuePattern = 10002;
    private const int ExpandCollapsePattern = 10005;
    private const int SelectionItemPattern = 10010;
    private const int TogglePattern = 10015;
    private const int ScrollItemPattern = 10017;

    /// <summary>Presses a button, menu item or link.</summary>
    public string? Invoke(int id) =>
        With<IUIAutomationInvokePattern>(id, InvokePattern, p => p.Invoke(), "has no Invoke pattern; try click");

    /// <summary>Replaces the text of an edit box or similar.</summary>
    public string? SetValue(int id, string value) =>
        With<IUIAutomationValuePattern>(id, ValuePattern, p => p.SetValue(value), "has no Value pattern; try click then type_text");

    /// <summary>Flips a checkbox or toggle button.</summary>
    public string? Toggle(int id) =>
        With<IUIAutomationTogglePattern>(id, TogglePattern, p => p.Toggle(), "has no Toggle pattern; try click");

    /// <summary>Selects a list item, tab or radio button.</summary>
    public string? Select(int id) =>
        With<IUIAutomationSelectionItemPattern>(id, SelectionItemPattern, p => p.Select(), "has no SelectionItem pattern; try click");

    /// <summary>Expands a tree item, combo box or menu.</summary>
    public string? Expand(int id) =>
        With<IUIAutomationExpandCollapsePattern>(id, ExpandCollapsePattern, p => p.Expand(), "has no ExpandCollapse pattern; try click");

    /// <summary>Collapses a tree item, combo box or menu.</summary>
    public string? Collapse(int id) =>
        With<IUIAutomationExpandCollapsePattern>(id, ExpandCollapsePattern, p => p.Collapse(), "has no ExpandCollapse pattern; try click");

    /// <summary>Scrolls an element into view inside its container.</summary>
    public string? ScrollIntoView(int id) =>
        With<IUIAutomationScrollItemPattern>(id, ScrollItemPattern, p => p.ScrollIntoView(), "has no ScrollItem pattern; try scroll");

    /// <summary>Gives an element keyboard focus.</summary>
    public string? Focus(int id)
    {
        if (!reader.TryGetElement(id, out var e))
        {
            return Unknown(id);
        }

        try
        {
            e.SetFocus();
            return null;
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            return $"could not focus #{id} (0x{ex.HResult:X8})";
        }
    }

    private string? With<T>(int id, int patternId, Action<T> action, string missing)
        where T : class
    {
        if (!reader.TryGetElement(id, out var e))
        {
            return Unknown(id);
        }

        try
        {
            if (e.GetCurrentPattern(patternId) is not T pattern)
            {
                return $"#{id} {missing}";
            }

            action(pattern);
            return null;
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            return $"#{id} failed (0x{ex.HResult:X8}); the element may be disabled or gone";
        }
    }

    private static string Unknown(int id) => $"#{id} is not in the current screen; look again";
}
