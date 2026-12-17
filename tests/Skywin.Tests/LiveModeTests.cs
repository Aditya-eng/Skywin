using System.Text.Json;
using System.Text.Json.Nodes;
using Skywin.Agent;
using Skywin.Core.Models;
using Skywin.Core.Tools;
using Skywin.Overlay;
using Skywin.Perception.Capture;
using Skywin.Perception.Uia;
using Skywin.Providers;
using Skywin.Voice;

namespace Skywin.Tests;

public class GeminiLiveTests
{
    private static JsonElement E(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Sanitize_removes_keywords_gemini_rejects_at_every_level()
    {
        var schema = E("""{"type":"object","additionalProperties":false,"properties":{"a":{"type":"object","additionalProperties":false,"default":1,"properties":{}}}}""");
        var clean = GeminiSchema.Sanitize(schema).ToJsonString();
        Assert.DoesNotContain("additionalProperties", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("default", clean, StringComparison.Ordinal);
        Assert.Contains("\"properties\"", clean, StringComparison.Ordinal);
    }

    [Fact]
    public void Setup_names_the_model_asks_for_audio_and_declares_every_tool()
    {
        var tools = LiveAgent.LiveTools(teaching: false);
        var setup = GeminiLiveClient.BuildSetup(new GeminiLiveOptions { Model = "gemini-3.8-live", ApiKey = "k", SystemInstruction = "s", Tools = tools, ResumeHandle = "h1" })["setup"]!;
        Assert.Equal("models/gemini-3.8-live", setup["model"]!.GetValue<string>());
        Assert.Equal("AUDIO", setup["generationConfig"]!["responseModalities"]![0]!.GetValue<string>());
        Assert.Equal(tools.Count, setup["tools"]![0]!["functionDeclarations"]!.AsArray().Count);
        Assert.Equal("h1", setup["sessionResumption"]!["handle"]!.GetValue<string>());
        Assert.DoesNotContain("\"k\"", setup.ToJsonString(), StringComparison.Ordinal); // the key travels as a header only
    }

    [Fact]
    public void Parses_tool_calls_transcripts_audio_usage_go_away_and_resume_handles()
    {
        string? handle = null;
        var events = new List<LiveEvent>();
        foreach (var json in new[]
        {
            """{"toolCall":{"functionCalls":[{"name":"click","args":{"id":5},"id":"call_1"}]}}""",
            """{"serverContent":{"inputTranscription":{"text":"open notepad"}}}""",
            """{"serverContent":{"modelTurn":{"parts":[{"inlineData":{"mimeType":"audio/pcm;rate=24000","data":"AAEC"}}]},"outputTranscription":{"text":"Opening"}}}""",
            """{"serverContent":{"turnComplete":true},"usageMetadata":{"promptTokenCount":1285,"responseTokenCount":67}}""",
            """{"serverContent":{"interrupted":true}}""",
            """{"toolCallCancellation":{"ids":["call_1"]}}""",
            """{"goAway":{"timeLeft":"12.5s"}}""",
            """{"sessionResumptionUpdate":{"newHandle":"abc","resumable":true}}""",
        })
        {
            events.AddRange(GeminiLiveClient.Parse(E(json), h => handle = h));
        }

        var call = Assert.IsType<LiveToolCalls>(events[0]).Calls.Single();
        Assert.Equal(("call_1", "click", 5), (call.Id, call.Name, call.Input.GetProperty("id").GetInt32()));
        Assert.Equal("open notepad", Assert.IsType<LiveUserTranscript>(events[1]).Text);
        Assert.Equal("Opening", Assert.IsType<LiveModelTranscript>(events[2]).Text);
        Assert.Equal(new byte[] { 0, 1, 2 }, Assert.IsType<LiveAudio>(events[3]).Pcm);
        Assert.Equal(new LiveTurnComplete(1285, 67), events[4]);
        Assert.IsType<LiveInterrupted>(events[5]);
        Assert.Equal("call_1", Assert.IsType<LiveToolCancelled>(events[6]).Ids.Single());
        Assert.Equal(TimeSpan.FromSeconds(12.5), Assert.IsType<LiveGoAway>(events[7]).TimeLeft);
        Assert.Equal("abc", handle);
    }

    [Fact]
    public void Live_tools_leave_out_conversation_tools_and_describe_frame_coordinates()
    {
        var tools = LiveAgent.LiveTools(teaching: false);
        Assert.DoesNotContain(tools, t => t.Name is ToolCatalog.Say or ToolCatalog.AskUser or ToolCatalog.Done);
        var click = tools.Single(t => t.Name == ToolCatalog.Click);
        Assert.Contains("0 (left edge) to 1000", click.InputSchema.GetProperty("properties").GetProperty("x").GetProperty("description").GetString(), StringComparison.Ordinal);

        var teaching = LiveAgent.LiveTools(teaching: true);
        Assert.DoesNotContain(teaching, t => ToolCatalog.Acting.Contains(t.Name));
        Assert.Contains(teaching, t => t.Name == ToolCatalog.Annotate);
    }

    [Fact]
    public void Frame_coordinates_map_to_screen_pixels_and_ids_are_untouched()
    {
        var frame = new PixelRect(100, 50, 1000, 500);
        var call = new ToolCall("1", "drag", E("""{"from_x":500,"from_y":1000,"to_x":0,"to_y":0,"id":7}"""));
        var mapped = LiveAgent.MapCoordinates(call, frame).Input;
        Assert.Equal(600, mapped.GetProperty("from_x").GetInt32());
        Assert.Equal(550, mapped.GetProperty("from_y").GetInt32());
        Assert.Equal(100, mapped.GetProperty("to_x").GetInt32());
        Assert.Equal(50, mapped.GetProperty("to_y").GetInt32());
        Assert.Equal(7, mapped.GetProperty("id").GetInt32());

        var box = LiveAgent.MapCoordinates(new ToolCall("2", "annotate", E("""{"shape":"box","x":100,"y":100,"width":200,"height":400}""")), frame).Input;
        Assert.Equal((200, 200), (box.GetProperty("width").GetInt32(), box.GetProperty("height").GetInt32()));
    }

    [Fact]
    public void Pcm_round_trips_through_floats()
    {
        float[] samples = [0f, 0.5f, -0.5f, 1f, -1f];
        var back = Pcm.ToFloat(Pcm.ToPcm16(samples));
        for (var i = 0; i < samples.Length; i++)
        {
            Assert.InRange(back[i], samples[i] - 0.001f, samples[i] + 0.001f);
        }
    }
}

public class FreshnessTests
{
    private static Frame Solid(PixelRect bounds, byte value)
    {
        var pixels = new byte[bounds.Width * bounds.Height * 4];
        Array.Fill(pixels, value);
        return new Frame(bounds, bounds.Width * 4, pixels);
    }

    [Fact]
    public void Identical_pixels_are_fresh_and_a_changed_region_is_not()
    {
        var bounds = new PixelRect(0, 0, 200, 200);
        var before = Solid(bounds, 40);
        var region = Freshness.RegionAround(100, 100, bounds);
        Assert.Equal(new PixelRect(68, 68, 64, 64), region);
        Assert.Equal(0, Freshness.ChangedCells(before, Solid(region, 40), region));
        Assert.Equal(1, Freshness.ChangedCells(before, Solid(region, 220), region));

        // A faint hover tint stays below the threshold.
        Assert.Equal(0, Freshness.ChangedCells(before, Solid(region, 52), region));
    }

    [Fact]
    public void Region_is_clipped_to_the_frame()
    {
        var bounds = new PixelRect(0, 0, 100, 100);
        Assert.Equal(new PixelRect(0, 0, 42, 42), Freshness.RegionAround(10, 10, bounds));
        Assert.False(Freshness.Covers(Solid(bounds, 0), 150, 10));
    }
}

public class ConfirmPlacementTests
{
    private static readonly (int X, int Y, int W, int H) Monitor = (0, 0, 1920, 1040);

    [Fact]
    public void Goes_below_the_target_centered_on_it()
    {
        Assert.Equal((450, 334), ConfirmPrompt.Place((500, 300, 100, 20), 200, 150, Monitor));
    }

    [Fact]
    public void Flips_above_near_the_bottom_and_stays_on_screen()
    {
        var (x, y) = ConfirmPrompt.Place((1850, 1000, 60, 20), 360, 200, Monitor);
        Assert.Equal(1000 - 200 - 14, y);
        Assert.True(x + 360 <= 1920);
    }

    [Fact]
    public void Without_a_target_goes_top_centre()
    {
        Assert.Equal((860, 56), ConfirmPrompt.Place(null, 200, 100, Monitor));
    }
}

public class McpServerTests
{
    private static McpServer Server(List<ToolCall> calls) => new(McpServer.DefaultTools(), (call, _) =>
    {
        calls.Add(call);
        return Task.FromResult(new McpToolResult("did " + call.Name, ImageJpeg: call.Name == "look" ? [1, 2, 3] : null));
    }, "0.2.0");

    [Fact]
    public async Task Initialize_negotiates_a_version_and_names_the_client()
    {
        var server = Server([]);
        var r = (await server.HandleAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","clientInfo":{"name":"claude-code"}}}""", default))!;
        Assert.Equal("2025-06-18", r["result"]!["protocolVersion"]!.GetValue<string>());
        Assert.Equal("skywin", r["result"]!["serverInfo"]!["name"]!.GetValue<string>());
        Assert.Equal("claude-code", server.ClientName);

        var odd = (await server.HandleAsync("""{"jsonrpc":"2.0","id":2,"method":"initialize","params":{"protocolVersion":"1999-01-01"}}""", default))!;
        Assert.Contains(odd["result"]!["protocolVersion"]!.GetValue<string>(), McpServer.Versions);
    }

    [Fact]
    public async Task Lists_screen_and_action_tools_but_not_conversation_tools()
    {
        var r = (await Server([]).HandleAsync("""{"jsonrpc":"2.0","id":"a","method":"tools/list"}""", default))!;
        var names = r["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToList();
        Assert.Contains(McpServer.ReadScreen, names);
        Assert.Contains(ToolCatalog.Click, names);
        Assert.DoesNotContain(ToolCatalog.AskUser, names);
        Assert.DoesNotContain(ToolCatalog.Done, names);
        Assert.Equal("a", r["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Calls_run_through_the_host_and_images_come_back_as_image_content()
    {
        var calls = new List<ToolCall>();
        var server = Server(calls);
        var r = (await server.HandleAsync("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"invoke","arguments":{"id":12}}}""", default))!;
        Assert.Equal("did invoke", r["result"]!["content"]![0]!["text"]!.GetValue<string>());
        Assert.Equal(12, calls.Single().Input.GetProperty("id").GetInt32());

        var look = (await server.HandleAsync("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"look"}}""", default))!;
        Assert.Equal("image", look["result"]!["content"]![1]!["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task Unknown_methods_and_tools_are_errors_and_notifications_get_no_reply()
    {
        var server = Server([]);
        Assert.Equal(-32601, (await server.HandleAsync("""{"jsonrpc":"2.0","id":5,"method":"resources/list"}""", default))!["error"]!["code"]!.GetValue<int>());
        Assert.Equal(-32602, (await server.HandleAsync("""{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"format_disk"}}""", default))!["error"]!["code"]!.GetValue<int>());
        Assert.Null(await server.HandleAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", default));
        Assert.Equal(-32700, (await server.HandleAsync("not json", default))!["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task Serves_newline_delimited_json_over_streams()
    {
        using var input = new StringReader("""{"jsonrpc":"2.0","id":1,"method":"ping"}""" + "\n\n");
        using var output = new StringWriter();
        await Server([]).RunAsync(input, output, default);
        var reply = JsonNode.Parse(output.ToString().Trim())!;
        Assert.Equal(1, reply["id"]!.GetValue<int>());
        Assert.NotNull(reply["result"]);
    }
}
