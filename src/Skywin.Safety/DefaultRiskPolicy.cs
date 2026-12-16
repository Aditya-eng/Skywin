using System.Text.Json;
using System.Text.RegularExpressions;
using Skywin.Core;

namespace Skywin.Safety;

/// <summary>
/// Rule-based gate for agent actions (CLAUDE.md §5 rules 3 and 6). Conservative: when an action
/// could send, pay, delete permanently, change system settings or run commands, the user reviews it.
/// </summary>
public sealed partial class DefaultRiskPolicy : IRiskPolicy
{
    private static readonly string[] MessagingApps =
    [
        "outlook", "olk", "thunderbird", "hxoutlook", "slack", "teams", "ms-teams", "discord", "whatsapp", "telegram",
        "signal", "skype", "zoom", "messenger",
    ];

    private static readonly string[] ShellApps =
    [
        "cmd", "powershell", "pwsh", "wt", "windowsterminal", "bash", "wsl", "regedit", "mmc", "taskschd", "gpedit", "diskpart",
        "control", "msiexec", "rundll32", "certmgr", "secpol", "services",
    ];

    private static readonly string[] RunnableExtensions =
    [
        ".exe", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".msi", ".msix", ".appx", ".reg", ".lnk", ".scr",
        ".com", ".hta", ".cpl", ".jar", ".py", ".sh",
    ];

    private readonly HashSet<string> _blockedApps;
    private readonly HashSet<string> _reviewApps;

    /// <summary>Creates a policy with the user's per-app lists.</summary>
    public DefaultRiskPolicy(IEnumerable<string> blockedApps, IEnumerable<string> reviewApps)
    {
        _blockedApps = new(blockedApps.Select(Normalize), StringComparer.OrdinalIgnoreCase) { "skywin", "skywin.app" };
        _reviewApps = new(reviewApps.Select(Normalize), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Creates a policy from settings.</summary>
    public DefaultRiskPolicy(SkywinSettings settings)
        : this(settings?.BlockedApps ?? [], settings?.ReviewApps ?? [])
    {
    }

    /// <inheritdoc />
    public RiskAssessment Assess(ActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var app = Normalize(context.App);

        if (context.Tool is "launch" or "open")
        {
            return AssessLaunch(context);
        }

        if (_blockedApps.Contains(app))
        {
            return new(RiskLevel.Blocked, $"{context.App} is on the blocked list (Settings → Apps)");
        }

        if (_reviewApps.Contains(app))
        {
            return new(RiskLevel.NeedsReview, $"every action in {context.App} needs your OK (Settings → Apps)");
        }

        if (context.TargetIsPassword && context.Tool is "type_text" or "set_value")
        {
            return new(RiskLevel.NeedsReview, "this types into a password field");
        }

        var isMessaging = MessagingApps.Contains(app) || MessagingWords().IsMatch(context.WindowTitle);

        switch (context.Tool)
        {
            // Toggles are left out: ticking "Delete after upload" commits nothing; the button that follows does.
            case "click" or "invoke" or "select":
                if (context.TargetName is { Length: > 0 } name && RiskyAction().Match(name) is { Success: true } m)
                {
                    return new(RiskLevel.NeedsReview, $"\"{name}\" looks like it will {Verb(m.Value)}");
                }

                break;

            case "type_text":
                if (Bool(context.Input, "submit") && isMessaging)
                {
                    return new(RiskLevel.NeedsReview, "pressing Enter here may send a message");
                }

                break;

            case "press_keys":
                var keys = Str(context.Input, "keys").ToLowerInvariant().Replace(" ", string.Empty, StringComparison.Ordinal);
                if (keys.Contains("shift+delete", StringComparison.Ordinal) || keys.Contains("shift+del", StringComparison.Ordinal))
                {
                    return new(RiskLevel.NeedsReview, "Shift+Delete deletes permanently, skipping the Recycle Bin");
                }

                if (keys is "win+r" or "win+x" or "ctrl+shift+esc" or "ctrl+alt+delete" or "ctrl+alt+del")
                {
                    return new(RiskLevel.NeedsReview, "this opens a system tool");
                }

                if (isMessaging && keys is "enter" or "return" or "ctrl+enter" or "alt+s" or "ctrl+shift+enter")
                {
                    return new(RiskLevel.NeedsReview, "this key may send a message");
                }

                break;
        }

        return RiskAssessment.Safe;
    }

    private RiskAssessment AssessLaunch(ActionContext context)
    {
        var target = context.App.Trim().Trim('"');
        var lower = target.ToLowerInvariant();
        var name = Normalize(Path.GetFileNameWithoutExtension(lower.Split(' ', 2)[0]));

        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && !uri.IsFile)
        {
            return uri.Scheme is "http" or "https" or "mailto"
                ? RiskAssessment.Safe
                : uri.Scheme.StartsWith("ms-settings", StringComparison.Ordinal)
                    ? new(RiskLevel.NeedsReview, "this opens Windows Settings")
                    : new(RiskLevel.NeedsReview, $"this opens a \"{uri.Scheme}:\" link, which hands control to another app");
        }

        if (_blockedApps.Contains(name))
        {
            return new(RiskLevel.Blocked, $"{name} is on the blocked list (Settings → Apps)");
        }

        if (ShellApps.Contains(name))
        {
            return new(RiskLevel.NeedsReview, $"{name} can run commands or change system settings");
        }

        // A bare app name ("notepad", "calc") is fine; a file path that runs code is not.
        var looksLikePath = lower.Contains('\\', StringComparison.Ordinal) || lower.Contains('/', StringComparison.Ordinal) || lower.Contains(' ', StringComparison.Ordinal);
        if (RunnableExtensions.Any(e => lower.EndsWith(e, StringComparison.Ordinal)) && (looksLikePath || !lower.EndsWith(".exe", StringComparison.Ordinal)))
        {
            return new(RiskLevel.NeedsReview, "this runs a program or script file");
        }

        return _reviewApps.Contains(name) ? new(RiskLevel.NeedsReview, $"every action in {name} needs your OK") : RiskAssessment.Safe;
    }

    private static string Verb(string word) => word.ToLowerInvariant() switch
    {
        var w when w.StartsWith("send", StringComparison.Ordinal) || w is "reply" or "reply all" or "forward" or "post" or "publish" or "tweet" or "share" or "submit" => "send or publish something",
        var w when w.Contains("delete", StringComparison.Ordinal) || w is "remove" or "erase" or "empty recycle bin" or "discard" or "wipe" or "format" or "reset" or "uninstall" => "delete or remove something",
        _ => "spend money or make a commitment",
    };

    private static string Normalize(string app)
    {
        var a = app.Trim().ToLowerInvariant();
        return a.EndsWith(".exe", StringComparison.Ordinal) ? a[..^4] : a;
    }

    private static bool Bool(JsonElement input, string name) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string Str(JsonElement input, string name) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

    [GeneratedRegex(@"\b(send(\s+now)?|reply(\s+all)?|forward|post|publish|tweet|share|submit|delete(\s+permanently)?|permanently\s+delete|remove|erase|empty\s+recycle\s+bin|discard|wipe|format|reset(\s+this\s+pc)?|uninstall|pay(\s+now)?|buy(\s+now)?|purchase|place\s+order|checkout|check\s+out|confirm\s+(order|payment|purchase)|transfer|donate|subscribe|withdraw)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RiskyAction();

    [GeneratedRegex(@"\b(inbox|message|chat|mail|compose|conversation|direct messages?|dm)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MessagingWords();
}
