using System.Text.Json;
using Skywin.Actuation;
using Skywin.Agent;
using Skywin.Core;
using Skywin.Core.Models;
using Skywin.Core.Tools;
using Skywin.Perception;
using Skywin.Perception.Search;
using Skywin.Perception.Uia;

namespace Skywin.Tests;

public class TextMatcherTests
{
    [Theory]
    [InlineData("SAM WORK", "SAM WORK", 100)]
    [InlineData("sam work", "SAM-WORK", 100)]
    [InlineData("SAM WORK", "SAM WORK profile", 90)]
    [InlineData("SAM WORK", "Open SAM WORK profile", 85)]
    [InlineData("samlee1990", "Google Account: Sam Lee (samlee1990@gmail.com)", 85)]
    [InlineData("sam", "samlee1990", 70)]
    [InlineData("Lee Sam", "Sam Lee", 60)]
    [InlineData("Compose", "Inbox", 0)]
    public void Scores_like_a_reader(string query, string candidate, int expected)
    {
        Assert.Equal(expected, TextMatcher.Score(query, candidate));
    }

    [Fact]
    public void A_near_miss_spelling_still_counts_a_little()
    {
        var s = TextMatcher.Score("Sam Lea", "Open Sam Lee profile");
        Assert.InRange(s, 45, 59);
    }
}

public class BrowserTests
{
    [Theory]
    [InlineData("open chrome, then open samlee1990 profile then draft a mail", "chrome")]
    [InlineData("Open it in Microsoft Edge", "msedge")]
    [InlineData("open edge and go to youtube", "msedge")]
    [InlineData("not edge, use Chrome please", "chrome")]
    [InlineData("search it on brave", "brave")]
    [InlineData("drag it to the left edge of the window", null)]
    [InlineData("draft a mail saying hi", null)]
    public void Knows_which_browser_the_user_named(string text, string? key)
    {
        Assert.Equal(key, Browsers.Mentioned(text)?.Key);
    }

    [Theory]
    [InlineData("msedge", "msedge")]
    [InlineData("Google Chrome", "chrome")]
    [InlineData("chrome --profile-directory=\"Profile 1\"", "chrome")]
    [InlineData("C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe", "chrome")]
    [InlineData("notepad", null)]
    public void Identifies_a_browser_in_a_launch_target(string app, string? key)
    {
        Assert.Equal(key, Browsers.Identify(app)?.Key);
    }

    private static readonly IReadOnlyList<BrowserProfile> Profiles = Browsers.ParseProfiles(JsonDocument.Parse("""
        {"profile":{"info_cache":{
          "Default":{"name":"Your Chrome","gaia_name":"Sam Lee","user_name":"samlee1990@gmail.com"},
          "Profile 2":{"name":"uni.example.edu","gaia_name":"SAM LEE","user_name":"sam.lee@uni.example.edu"},
          "Profile 4":{"name":"SAM WORK","gaia_name":"Sam lee","user_name":"work@example.com"},
          "Profile 5":{"name":"Family","gaia_name":"Family","user_name":"family@example.com"}
        }}}
        """).RootElement);

    [Theory]
    [InlineData("samlee1990", "Default")]
    [InlineData("samlee1990@gmail.com", "Default")]
    [InlineData("SAM WORK", "Profile 4")]
    [InlineData("family", "Profile 5")]
    [InlineData("uni", "Profile 2")]
    public void Finds_a_profile_by_name_account_or_email(string query, string directory)
    {
        Assert.Equal(directory, Browsers.MatchProfile(Profiles, query).Single().Directory);
    }

    [Fact]
    public void Several_profiles_with_the_same_account_name_are_reported_not_guessed()
    {
        Assert.Equal(3, Browsers.MatchProfile(Profiles, "Sam Lee").Count);
        Assert.Empty(Browsers.MatchProfile(Profiles, "Work account"));
    }
}

public class ScreenSearchRankingTests
{
    private static TextMatch M(string text, string role, int x, int y, int w, int h, int score, int textScore, bool ocr = false) =>
        new(text, role, new PixelRect(x, y, w, h), 1, "chrome", score, textScore, ocr);

    [Fact]
    public void The_card_a_label_belongs_to_beats_the_rename_box_and_the_more_actions_button()
    {
        var ranked = ScreenSearch.Rank(
        [
            M("SAM WORK", "edit", 875, 717, 248, 37, 100 - 25 + 12, 100),
            M("More actions for SAM WORK", "button", 1118, 690, 55, 55, 85 + 8 + 12, 85),
            M("Open SAM WORK profile", "button", 817, 681, 365, 402, 85 + 8 + 12, 85),
            M("SAM WORK", "text", 923, 727, 151, 19, 100 - 3 + 12, 100, ocr: true),
        ]);

        Assert.Equal("Open SAM WORK profile", ranked[0].Text);
        Assert.DoesNotContain(ranked.Take(2), m => m.Role == "edit");
    }

    [Fact]
    public void A_click_on_a_label_hits_the_smallest_clickable_element_around_it()
    {
        var edit = new UiNode(3, "edit", "SAM WORK", null, null, new PixelRect(875, 717, 248, 37), UiState.None, []);
        var more = new UiNode(4, "button", "More actions for SAM WORK", null, null, new PixelRect(1118, 690, 55, 55), UiState.None, []);
        var card = new UiNode(2, "button", "Open SAM WORK profile", null, null, new PixelRect(817, 681, 365, 402), UiState.None, [edit, more]);
        var root = new UiNode(1, "window", "Chrome", null, null, new PixelRect(0, 0, 2000, 1500), UiState.None, [card]);

        Assert.Equal(2, ToolDispatcher.ClickableAt(root, new PixelRect(923, 727, 151, 19))!.Id);
        Assert.Equal(4, ToolDispatcher.ClickableAt(root, new PixelRect(1130, 700, 30, 30))!.Id);
        Assert.Null(ToolDispatcher.ClickableAt(root, new PixelRect(10, 10, 5, 5)));
    }
}

public sealed class LaunchRoutingTests : IDisposable
{
    private readonly ScreenObserver _observer = new();

    private ActionExecutor Executor(Browser? preferred) =>
        new(_observer, new TestGate(), new FixedPolicy(RiskLevel.Safe), new MemoryLog()) { DryRun = true, PreferredBrowser = preferred };

    private static ToolCall Call(string name, string json) => new("1", name, JsonDocument.Parse(json).RootElement);

    [Fact]
    public async Task The_browser_the_user_named_is_started_even_when_the_model_picks_another()
    {
        var result = await Executor(Browsers.Known.Single(b => b.Key == "chrome")).ExecuteAsync(Call(ToolCatalog.Launch, """{"app":"msedge"}"""), default);
        Assert.False(result.IsError, result.Text);
        Assert.Contains("would start chrome", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Web_addresses_open_in_the_browser_the_user_named()
    {
        var result = await Executor(Browsers.Known.Single(b => b.Key == "chrome")).ExecuteAsync(Call(ToolCatalog.Open, """{"target":"https://mail.google.com"}"""), default);
        Assert.Contains("would open chrome https://mail.google.com", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_named_browser_nothing_is_rerouted()
    {
        var result = await Executor(null).ExecuteAsync(Call(ToolCatalog.Launch, """{"app":"notepad"}"""), default);
        Assert.Contains("would start notepad", result.Text, StringComparison.Ordinal);
        var profile = await Executor(null).ExecuteAsync(Call(ToolCatalog.Launch, """{"app":"notepad","profile":"x"}"""), default);
        Assert.True(profile.IsError);
    }

    public void Dispose() => _observer.Dispose();
}
