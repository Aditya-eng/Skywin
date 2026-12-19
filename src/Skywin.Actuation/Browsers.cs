using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Skywin.Perception.Search;

namespace Skywin.Actuation;

/// <summary>A browser Skywin knows how to start, and where it keeps its profiles.</summary>
/// <param name="Key">Short id, also its executable name without .exe ("chrome", "msedge"...).</param>
/// <param name="Name">What people call it.</param>
/// <param name="UserData">Chromium "User Data" folder, or null when profiles are not supported.</param>
public sealed record Browser(string Key, string Name, string? UserData);

/// <summary>A browser profile: its folder name (for --profile-directory) and what the user sees.</summary>
public sealed record BrowserProfile(string Directory, string DisplayName, string? AccountName, string? Email);

/// <summary>
/// Knows the installed browsers, which one the user asked for, and their profiles, so that
/// "open Chrome as Sam" starts Chrome (not the default browser or one the model guessed)
/// in that profile, without the profile picker. Profile emails are only matched locally.
/// </summary>
public static partial class Browsers
{
    private static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>Browsers Skywin recognises.</summary>
    public static IReadOnlyList<Browser> Known { get; } =
    [
        new("chrome", "Google Chrome", Path.Combine(Local, "Google", "Chrome", "User Data")),
        new("msedge", "Microsoft Edge", Path.Combine(Local, "Microsoft", "Edge", "User Data")),
        new("brave", "Brave", Path.Combine(Local, "BraveSoftware", "Brave-Browser", "User Data")),
        new("firefox", "Firefox", null),
        new("opera", "Opera", null),
        new("vivaldi", "Vivaldi", Path.Combine(Local, "Vivaldi", "User Data")),
    ];

    /// <summary>The browser a launch target or command names ("Google Chrome", "chrome.exe --x", "msedge"), or null.</summary>
    public static Browser? Identify(string app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var first = WindowControl.SplitCommand(app).File;
        var name = Path.GetFileNameWithoutExtension(first).ToLowerInvariant();
        var whole = TextMatcher.Normalize(app);
        return Known.FirstOrDefault(b => name == b.Key || whole == TextMatcher.Normalize(b.Name) || (b.Key == "msedge" && whole is "edge" or "microsoft edge")
            || (b.Key == "chrome" && whole is "google chrome") || (b.Key == "brave" && whole is "brave browser"));
    }

    /// <summary>
    /// The browser the user asked for in their own words (the last one mentioned wins: "not
    /// Edge, use Chrome" means Chrome). Null when they named none.
    /// </summary>
    public static Browser? Mentioned(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        Browser? last = null;
        var lastAt = -1;
        foreach (Match m in MentionPattern().Matches(text))
        {
            var word = m.Groups["b"].Value.ToLowerInvariant();
            var browser = word switch
            {
                "chrome" or "google chrome" => Known[0],
                "msedge" or "microsoft edge" or "edge" => Known[1],
                "brave" => Known[2],
                "firefox" => Known[3],
                "opera" => Known[4],
                "vivaldi" => Known[5],
                _ => null,
            };
            if (browser is not null && m.Index > lastAt)
            {
                (last, lastAt) = (browser, m.Index);
            }
        }

        return last;
    }

    /// <summary>Installed browsers (registered in App Paths), in <see cref="Known"/> order.</summary>
    public static IReadOnlyList<Browser> Installed() =>
        Known.Where(b => AppPath(b.Key + ".exe") is not null || (b.Key == "opera" && AppPath("launcher.exe") is not null)).ToList();

    /// <summary>The user's default web browser, or null when it is not one Skywin knows.</summary>
    public static Browser? Default()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
        var progId = key?.GetValue("ProgId") as string ?? string.Empty;
        return progId switch
        {
            _ when progId.StartsWith("ChromeHTML", StringComparison.OrdinalIgnoreCase) => Known[0],
            _ when progId.StartsWith("MSEdge", StringComparison.OrdinalIgnoreCase) => Known[1],
            _ when progId.StartsWith("Brave", StringComparison.OrdinalIgnoreCase) => Known[2],
            _ when progId.StartsWith("Firefox", StringComparison.OrdinalIgnoreCase) => Known[3],
            _ when progId.StartsWith("Opera", StringComparison.OrdinalIgnoreCase) => Known[4],
            _ when progId.StartsWith("Vivaldi", StringComparison.OrdinalIgnoreCase) => Known[5],
            _ => null,
        };
    }

    /// <summary>The browser's profiles, read from its Local State file. Empty when it has none or does not support them.</summary>
    public static IReadOnlyList<BrowserProfile> Profiles(Browser browser)
    {
        ArgumentNullException.ThrowIfNull(browser);
        var file = browser.UserData is null ? null : Path.Combine(browser.UserData, "Local State");
        if (file is null || !File.Exists(file))
        {
            return [];
        }

        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            return ParseProfiles(doc.RootElement);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Profiles from a parsed Local State document.</summary>
    public static IReadOnlyList<BrowserProfile> ParseProfiles(JsonElement localState)
    {
        if (!localState.TryGetProperty("profile", out var profile) || !profile.TryGetProperty("info_cache", out var cache) || cache.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        return cache.EnumerateObject().Select(p => new BrowserProfile(
            p.Name,
            Str(p.Value, "name") ?? p.Name,
            Str(p.Value, "gaia_name"),
            Str(p.Value, "user_name"))).ToList();

        static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
    }

    /// <summary>
    /// Profiles matching what the user called one: its name in the picker, the account's name, or
    /// the email (or the part before @). Best matches only; several means the user must choose.
    /// </summary>
    public static IReadOnlyList<BrowserProfile> MatchProfile(IReadOnlyList<BrowserProfile> profiles, string query)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(query);
        var scored = profiles.Select(p => (Profile: p, Score: new[]
            {
                TextMatcher.Score(query, p.DisplayName),
                TextMatcher.Score(query, p.AccountName ?? string.Empty),
                TextMatcher.Score(query, p.Email ?? string.Empty),
                TextMatcher.Score(query, p.Email?.Split('@')[0] ?? string.Empty),
                TextMatcher.Score(query, p.Directory),
            }.Max())).Where(x => x.Score >= 60).ToList();
        if (scored.Count == 0)
        {
            return [];
        }

        var best = scored.Max(x => x.Score);
        return scored.Where(x => x.Score == best).Select(x => x.Profile).ToList();
    }

    /// <summary>Full path of an executable registered in App Paths, or null.</summary>
    public static string? AppPath(string exe)
    {
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
            if (key?.GetValue(null) is string path && path.Trim('"') is { Length: > 0 } p && File.Exists(p))
            {
                return p;
            }
        }

        return null;
    }

    [GeneratedRegex(@"\b(?<b>google chrome|chrome|microsoft edge|msedge|brave|firefox|opera|vivaldi)\b|(?:\b(?:open|in|on|use|using|launch|start|with|via)\s+)(?<b>edge)\b|\b(?<b>edge)\s+browser\b", RegexOptions.IgnoreCase)]
    private static partial Regex MentionPattern();
}
