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
    [InlineData("...more", "Control your music, videos, and more", true)]
    [InlineData("tech", "a tech obsessed kid making videos", true)]
    [InlineData("...more", "more ", false)]
    [InlineData("...more", "...more", false)]
    [InlineData("SAM WORK", "SAM WORK samlee1990@example.com work profile", false)]
    [InlineData("Save", "Save as", false)]
    [InlineData("Show transcript", "Show transcript", false)]
    [InlineData("Open the settings page now", "Open the settings page now please", false)]
    public void A_short_query_inside_a_long_label_is_only_a_fragment(string query, string label, bool fragment) =>
        Assert.Equal(fragment, TextMatcher.IsFragment(query, label));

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
        Assert.Contains("would open chrome --new-window https://mail.google.com", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_private_window_and_a_url_go_on_the_command_line()
    {
        var result = await Executor(Browsers.Known.Single(b => b.Key == "brave")).ExecuteAsync(Call(ToolCatalog.Launch, """{"app":"brave","url":"youtube.com","private":true,"profile":""}"""), default);
        Assert.False(result.IsError, result.Text);
        Assert.Contains("brave --incognito https://youtube.com", result.Text, StringComparison.Ordinal);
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

public class PageTextTests
{
    private static int _id;

    private static UiNode N(string role, string name, int x, int y, int w, int h, params UiNode[] kids) =>
        new(++_id, role, name, null, null, new PixelRect(x, y, w, h), UiState.None, kids);

    // Shaped like a video page as a browser flattens it: description, comments, then the
    // transcript panel's title, header and segment blocks, then recommendations, all siblings.
    private static UiNode FlatVideoPage() => N("document", "Video", 0, 0, 3000, 2000,
        N("group", "", 0, 0, 3000, 20000,
            N("group", "", 30, 500, 2200, 400,
                N("text", "Transcript", 50, 600, 170, 50),
                N("text", "Follow along using the transcript.", 50, 660, 400, 30),
                N("button", "Show transcript", 50, 700, 260, 80)),
            N("text", "Great tech video, tech tech", 130, 3000, 2000, 40),
            N("text", "Transcript", 2300, 450, 720, 57),
            N("button", "Close", 3040, 440, 80, 80),
            N("group", "", 2300, 556, 790, 86, N("edit", "Search transcript", 2320, 570, 740, 46)),
            N("group", "", 2290, -4700, 800, 4500,
                N("button", "Chapter 1: Intro", 2290, -4700, 800, 90, N("text", "Chapter 1: Intro", 2300, -4690, 770, 58)),
                N("button", "2 seconds I love tech, tech-obsessed since a kid", 2290, -4600, 800, 140),
                N("button", "9 seconds Technology changes; TECH stays", 2290, -4450, 800, 140)),
            N("group", "", 2290, -199, 800, 2000,
                N("button", "1 minute The tech's future", 2290, -150, 800, 140)),
            N("tablist", "", 2270, 1380, 1510, 80),
            N("group", "", 2270, 1470, 860, 300, N("link", "Best tech of the year", 2270, 1470, 860, 300))));

    [Fact]
    public void A_flattened_panel_is_read_by_its_column_and_counted_exactly()
    {
        var section = PageText.Read(FlatVideoPage(), "Transcript")!;
        Assert.DoesNotContain(section.Lines, l => l.Contains("Great tech video", StringComparison.Ordinal)); // a comment
        Assert.DoesNotContain(section.Lines, l => l.Contains("Best tech of the year", StringComparison.Ordinal)); // a recommendation
        Assert.Single(section.Lines, l => l == "Chapter 1: Intro"); // the label and its text node once

        var count = PageText.Count(section.Lines, "tech");
        Assert.Equal(4, count.Exact); // tech, tech-obsessed, TECH, tech's
        Assert.Equal(1, count.Longer["technology"]);
        Assert.Contains("4 times", PageText.Describe(count, section), StringComparison.Ordinal);
    }

    [Fact]
    public void A_section_in_its_own_container_is_read_whole_and_a_missing_one_is_null()
    {
        var page = N("document", "Article", 0, 0, 1000, 1000,
            N("group", "", 0, 0, 700, 300, N("heading", "Comments", 0, 0, 300, 40), N("text", "first tech", 0, 50, 900, 30), N("text", "second", 0, 90, 900, 30)),
            N("text", "tech outside", 0, 400, 900, 30));
        var section = PageText.Read(page, "Comments")!;
        Assert.Equal(["Comments", "first tech", "second"], section.Lines);
        Assert.Equal(2, PageText.Count(PageText.Read(page)!.Lines, "tech").Exact);
        Assert.Null(PageText.Read(page, "Transcript"));
    }
}

public class ConversationSizeTests
{
    [Fact]
    public void Only_the_newest_full_screen_and_later_ones_are_kept_and_one_screenshot()
    {
        var messages = new System.Text.Json.Nodes.JsonArray
        {
            new System.Text.Json.Nodes.JsonObject { ["role"] = "system", ["content"] = "rules" },
            new System.Text.Json.Nodes.JsonObject { ["role"] = "user", ["content"] = "Task\n<screen app=\"brave\" window=\"A\" view=\"full\">\n#1 big tree\n</screen>" },
            new System.Text.Json.Nodes.JsonObject { ["role"] = "tool", ["content"] = "<screen app=\"brave\" window=\"B\" view=\"full\">\n#2 another big tree\n</screen>" },
            new System.Text.Json.Nodes.JsonObject
            {
                ["role"] = "user",
                ["content"] = new System.Text.Json.Nodes.JsonArray
                {
                    new System.Text.Json.Nodes.JsonObject { ["type"] = "text", ["text"] = "<screen app=\"brave\" window=\"C\" view=\"full\">\n#3 newest\n</screen>" },
                    new System.Text.Json.Nodes.JsonObject { ["type"] = "image_url", ["image_url"] = "old" },
                },
            },
            new System.Text.Json.Nodes.JsonObject
            {
                ["role"] = "user",
                ["content"] = new System.Text.Json.Nodes.JsonArray
                {
                    new System.Text.Json.Nodes.JsonObject { ["type"] = "text", ["text"] = "<screen app=\"brave\" window=\"C\" view=\"changes\">\n+ #4\n</screen>" },
                    new System.Text.Json.Nodes.JsonObject { ["type"] = "image_url", ["image_url"] = "new" },
                },
            },
        };

        Skywin.Providers.ScreenHistory.Elide(messages);
        var json = System.Text.RegularExpressions.Regex.Unescape(messages.ToJsonString());
        Assert.DoesNotContain("big tree", json, StringComparison.Ordinal);
        Assert.Contains("Task", json, StringComparison.Ordinal);
        Assert.Contains("window=\"A\" view=\"omitted\"", messages[1]!["content"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("#3 newest", json, StringComparison.Ordinal);
        Assert.Contains("+ #4", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"old\"", json, StringComparison.Ordinal);
        Assert.Contains("\"new\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Rate_limits_are_waited_out_as_asked_but_a_daily_quota_is_not()
    {
        Assert.Equal(TimeSpan.FromSeconds(38), Skywin.Providers.RateLimit.RetryDelay(429, "{\"retryDelay\": \"37s\", \"quotaMetric\": \"input_token_count\"}", null, 0));
        Assert.Equal(TimeSpan.FromSeconds(11), Skywin.Providers.RateLimit.RetryDelay(503, "overloaded", TimeSpan.FromSeconds(10), 0));
        Assert.Null(Skywin.Providers.RateLimit.RetryDelay(429, "quota GenerateRequestsPerDayPerProjectPerModel", null, 0));
        Assert.Null(Skywin.Providers.RateLimit.RetryDelay(400, "bad request", null, 0));
        Assert.Contains("daily quota", Skywin.Providers.RateLimit.Describe(429, "gemini", "PerDay"), StringComparison.Ordinal);
    }
}

public class BrowserRequestTests
{
    [Theory]
    [InlineData("open brave private windows go to any of my bookmarks", true)]
    [InlineData("open an incognito tab", true)]
    [InlineData("open youtube in brave", false)]
    public void Notices_a_private_window_request(string text, bool expected) => Assert.Equal(expected, Browsers.MentionsPrivate(text));

    [Theory]
    [InlineData("youtube.com", true)]
    [InlineData("youtube.com/@channel/videos", true)]
    [InlineData("https://example.org/a b", true)]
    [InlineData("notepad", false)]
    [InlineData("report.docx", false)]
    [InlineData("C:\\Users\\me\\file.txt", false)]
    [InlineData("ms-settings:", false)]
    public void Knows_a_web_address(string target, bool expected) => Assert.Equal(expected, ActionExecutor.IsWebAddress(target));

    [Fact]
    public void Reads_bookmarks_with_their_folders_and_skips_non_web_ones()
    {
        var marks = Browsers.ParseBookmarks(JsonDocument.Parse("""
            {"roots":{
              "bookmark_bar":{"name":"Bookmarks bar","type":"folder","children":[
                {"type":"url","name":"News","url":"https://news.example.com/"},
                {"type":"folder","name":"Dev","children":[{"type":"url","name":"Docs","url":"https://docs.example.com/"}]},
                {"type":"url","name":"Settings","url":"chrome://settings/"}]},
              "other":{"name":"Other bookmarks","type":"folder","children":[]}}}
            """).RootElement);
        Assert.Equal(2, marks.Count);
        Assert.Contains(marks, m => m.Folder == "Bookmarks bar/Dev" && m.Url == "https://docs.example.com/");
    }
}

public class ClickTargetTests
{
    [Fact]
    public void A_matched_button_is_pressed_itself_not_a_smaller_button_over_its_centre()
    {
        var clear = new UiNode(3, "button", "Cancel", null, null, new PixelRect(950, 100, 60, 60), UiState.None, []);
        var search = new UiNode(2, "button", "Search", null, null, new PixelRect(600, 90, 800, 80), UiState.None, [clear]);
        var root = new UiNode(1, "window", "Brave", null, null, new PixelRect(0, 0, 2000, 1500), UiState.None, [search]);

        var uia = new TextMatch("Search", "button", search.Bounds, 1, "brave", 100, 100, FromOcr: false);
        Assert.Equal(2, ToolDispatcher.Target(root, uia)!.Id);

        var label = new TextMatch("Search", "text", new PixelRect(960, 110, 40, 40), 1, "brave", 100, 100, FromOcr: true);
        Assert.Equal(2, ToolDispatcher.Target(root, label)!.Id); // the clickable carrying the words beats the smaller one
    }
    [Fact]
    public void A_button_that_moved_is_found_again_by_name_never_swapped_for_what_is_under_its_old_spot()
    {
        // "Show transcript" was found at y=1082; the page then scrolled and a view count sits there now.
        var views = new UiNode(5, "listitem", "Views4,037,804", null, null, new PixelRect(300, 1060, 200, 40), UiState.None, []);
        var moved = new UiNode(6, "button", "Show transcript", null, null, new PixelRect(120, 640, 180, 40), UiState.None, []);
        var root = new UiNode(1, "window", "Brave", null, null, new PixelRect(0, 0, 2000, 1500), UiState.None, [views, moved]);
        var found = new TextMatch("Show transcript", "button", new PixelRect(120, 1062, 180, 40), 1, "brave", 120, 100, FromOcr: false);

        Assert.Equal(6, ToolDispatcher.Target(root, found)!.Id);

        var gone = new UiNode(1, "window", "Brave", null, null, new PixelRect(0, 0, 2000, 1500), UiState.None, [views]);
        Assert.Null(ToolDispatcher.Target(gone, found with { Bounds = new PixelRect(300, 1062, 180, 40) }));
    }
}

public class PageTextInputTests
{
    [Fact]
    public void Text_typed_into_a_search_box_is_not_counted_as_page_content()
    {
        var box = new UiNode(2, "edit", "Search transcript", "tech", null, new PixelRect(0, 0, 500, 40), UiState.None, []);
        var line = new UiNode(3, "button", "7 seconds tech CEO interviews", null, null, new PixelRect(0, 50, 500, 40), UiState.None, []);
        var root = new UiNode(1, "document", "Video", null, null, new PixelRect(0, 0, 1000, 1000), UiState.None, [box, line]);
        Assert.Equal(1, PageText.Count(PageText.Read(root)!.Lines, "tech").Exact);
    }

    [Fact]
    public void The_glimpse_below_lists_the_main_column_in_page_order_without_side_menus_or_numbers()
    {
        var view = new PixelRect(0, 0, 3000, 1800);
        var menu = new UiNode(2, "link", "Downloads", null, null, new PixelRect(20, 1900, 400, 80), UiState.Offscreen, []);
        var title = new UiNode(3, "link", "Newest video 13 minutes", null, null, new PixelRect(500, 1950, 420, 46), UiState.Offscreen, []);
        var views = new UiNode(4, "text", "3.3m", null, null, new PixelRect(530, 2020, 60, 35), UiState.Offscreen, []);
        var age = new UiNode(5, "text", "1 day ago", null, null, new PixelRect(610, 2020, 120, 35), UiState.Offscreen, []);
        var visible = new UiNode(6, "link", "On screen", null, null, new PixelRect(500, 900, 420, 46), UiState.None, []);
        var far = new UiNode(7, "link", "Far below", null, null, new PixelRect(500, 9000, 420, 46), UiState.Offscreen, []);
        var root = new UiNode(1, "document", "Channel", null, null, view, UiState.None, [visible, menu, title, views, age, far]);
        Assert.Equal(["Newest video 13 minutes", "1 day ago"], PageText.BelowFold(root, view));
    }
}
