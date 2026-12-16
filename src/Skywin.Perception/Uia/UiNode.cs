namespace Skywin.Perception.Uia;

/// <summary>Screen rectangle in physical pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    /// <summary>True when the rectangle has no area.</summary>
    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>Centre point, where a click on this element would land.</summary>
    public (int X, int Y) Center => (X + (Width / 2), Y + (Height / 2));
}

/// <summary>Element states worth telling the model about.</summary>
[Flags]
public enum UiState
{
    None = 0,
    Focused = 1,
    Disabled = 2,
    Offscreen = 4,
    Password = 8,
    Selected = 16,
    Checked = 32,
    Unchecked = 64,
    Indeterminate = 128,
    Expanded = 256,
    Collapsed = 512,
    ReadOnly = 1024,
}

/// <summary>
/// One accessibility element, copied out of UIA so the rest of Skywin never touches COM.
/// </summary>
/// <param name="Id">Short id that stays the same for the same element across snapshots in a session.</param>
/// <param name="Role">Short role name, e.g. <c>button</c>, <c>edit</c>.</param>
/// <param name="Name">Accessible name (label).</param>
/// <param name="Value">Value text for edits, combos, sliders; null if none. Never set for password fields.</param>
/// <param name="AutomationId">Developer-assigned id, useful for re-finding the element.</param>
/// <param name="Bounds">On-screen rectangle.</param>
/// <param name="State">State flags.</param>
/// <param name="Children">Child elements in tree order.</param>
public sealed record UiNode(
    int Id,
    string Role,
    string Name,
    string? Value,
    string? AutomationId,
    PixelRect Bounds,
    UiState State,
    IReadOnlyList<UiNode> Children)
{
    /// <summary>Visits this node and all descendants depth-first.</summary>
    public IEnumerable<UiNode> DescendantsAndSelf()
    {
        yield return this;
        foreach (var child in Children)
        {
            foreach (var n in child.DescendantsAndSelf())
            {
                yield return n;
            }
        }
    }
}

/// <summary>A snapshot of one top-level window.</summary>
/// <param name="Root">The window element.</param>
/// <param name="ProcessName">Executable name without extension.</param>
/// <param name="ProcessId">Owning process id.</param>
/// <param name="Elapsed">How long the UIA fetch took.</param>
public sealed record UiSnapshot(UiNode Root, string ProcessName, int ProcessId, TimeSpan Elapsed)
{
    /// <summary>Total element count.</summary>
    public int Count => Root.DescendantsAndSelf().Count();
}
