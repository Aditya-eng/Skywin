using System.Text.Json;

namespace Skywin.Core;

/// <summary>Everything the risk policy knows about an action before it runs.</summary>
/// <param name="Tool">Tool name.</param>
/// <param name="Input">Tool arguments.</param>
/// <param name="App">Process name of the window being acted on.</param>
/// <param name="WindowTitle">Its title.</param>
/// <param name="TargetRole">Role of the target element, when there is one.</param>
/// <param name="TargetName">Name of the target element, when there is one.</param>
/// <param name="TargetIsPassword">True when the target is a password field.</param>
public sealed record ActionContext(
    string Tool,
    JsonElement Input,
    string App,
    string WindowTitle,
    string? TargetRole,
    string? TargetName,
    bool TargetIsPassword);

/// <summary>The policy's verdict.</summary>
public sealed record RiskAssessment(RiskLevel Level, string Reason)
{
    /// <summary>No concerns.</summary>
    public static RiskAssessment Safe { get; } = new(RiskLevel.Safe, string.Empty);
}

/// <summary>Decides whether an action may run, needs the user's review, or is blocked.</summary>
public interface IRiskPolicy
{
    /// <summary>Assesses one action.</summary>
    RiskAssessment Assess(ActionContext context);
}
