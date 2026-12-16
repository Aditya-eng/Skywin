namespace Skywin.Perception.Uia;

/// <summary>UIA_*PropertyId values used by Skywin (from UIAutomationClient.h).</summary>
internal static class UiaPropertyIds
{
    public const int RuntimeId = 30000;
    public const int BoundingRectangle = 30001;
    public const int ProcessId = 30002;
    public const int ControlType = 30003;
    public const int Name = 30005;
    public const int HasKeyboardFocus = 30008;
    public const int IsEnabled = 30010;
    public const int AutomationId = 30011;
    public const int IsPassword = 30019;
    public const int IsOffscreen = 30022;
    public const int IsExpandCollapsePatternAvailable = 30028;
    public const int IsSelectionItemPatternAvailable = 30036;
    public const int IsTogglePatternAvailable = 30041;
    public const int IsValuePatternAvailable = 30043;
    public const int ValueValue = 30045;
    public const int ValueIsReadOnly = 30046;
    public const int ExpandCollapseState = 30070;
    public const int SelectionItemIsSelected = 30079;
    public const int ToggleState = 30086;

    public static readonly int[] Snapshot =
    [
        RuntimeId, BoundingRectangle, ProcessId, ControlType, Name, HasKeyboardFocus, IsEnabled, AutomationId,
        IsPassword, IsOffscreen, IsExpandCollapsePatternAvailable, IsSelectionItemPatternAvailable,
        IsTogglePatternAvailable, IsValuePatternAvailable, ValueValue, ValueIsReadOnly, ExpandCollapseState, SelectionItemIsSelected, ToggleState,
    ];

    /// <summary>Property changes that alter what the formatter prints.</summary>
    public static readonly int[] Watched =
    [
        Name, ValueValue, IsEnabled, ExpandCollapseState, SelectionItemIsSelected, ToggleState,
    ];
}
