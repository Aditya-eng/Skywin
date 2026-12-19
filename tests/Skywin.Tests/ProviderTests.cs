using System.Net;
using System.Text;
using System.Text.Json;
using Skywin.Core.Models;
using Skywin.Providers;

namespace Skywin.Tests;

public class ContentBlockAccumulatorTests
{
    private static JsonElement E(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Rebuilds_text_thinking_and_tool_use_and_emits_tool_on_block_stop()
    {
        var acc = new ContentBlockAccumulator();
        string[] stream =
        [
            """{"type":"message_start","message":{"usage":{"input_tokens":1200}}}""",
            """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":""}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"plan"}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"sig123"}}""",
            """{"type":"content_block_stop","index":0}""",
            """{"type":"content_block_start","index":1,"content_block":{"type":"text","text":""}}""",
            """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"Saving "}}""",
            """{"type":"content_block_delta","index":1,"delta":{"type":"text_delta","text":"now."}}""",
            """{"type":"content_block_stop","index":1}""",
            """{"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"toolu_1","name":"press_keys","input":{}}}""",
            """{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{\"keys\":"}}""",
            """{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":" \"ctrl+s\"}"}}""",
        ];

        var texts = new StringBuilder();
        foreach (var line in stream)
        {
            var (t, tool) = acc.Apply(E(line));
            texts.Append(t);
            Assert.Null(tool);
        }

        var (_, done) = acc.Apply(E("""{"type":"content_block_stop","index":2}"""));
        acc.Apply(E("""{"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":42}}"""));

        Assert.Equal("Saving now.", texts.ToString());
        Assert.NotNull(done);
        Assert.Equal("ctrl+s", done!["input"]!["keys"]!.GetValue<string>());
        Assert.Equal("tool_use", acc.StopReason);
        Assert.Equal(1200, acc.InputTokens);
        Assert.Equal(42, acc.OutputTokens);

        var blocks = acc.Blocks;
        Assert.Equal(3, blocks.Count);
        Assert.Equal("sig123", blocks[0]["signature"]!.GetValue<string>());
        Assert.Equal("plan", blocks[0]["thinking"]!.GetValue<string>());
    }

    [Fact]
    public void Truncated_tool_json_becomes_an_invalid_marker()
    {
        var node = ContentBlockAccumulator.ParseInput("{\"keys\": \"ctr");
        Assert.NotNull(node["__invalid_json"]);
        Assert.Empty(ContentBlockAccumulator.ParseInput("  ").AsObject());
    }
}

public class ChatCompletionsProviderTests
{
    private sealed class FakeHandler(string sse) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };
        }
    }

    [Fact]
    public async Task Streams_text_and_tool_calls_and_round_trips_history()
    {
        var sse = string.Join("\n\n",
        [
            """data: {"choices":[{"delta":{"content":"On it."}}]}""",
            """data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_a","function":{"name":"invoke","arguments":"{\"id\":"}}]}}]}""",
            """data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"7}"}}]}}]}""",
            """data: {"choices":[{"delta":{"tool_calls":[{"index":1,"id":"call_b","function":{"name":"done","arguments":"{\"summary\":\"ok\"}"}}]}}]}""",
            """data: {"choices":[{"delta":{},"finish_reason":"tool_calls"}]}""",
            """data: {"choices":[],"usage":{"prompt_tokens":10,"completion_tokens":5}}""",
            "data: [DONE]",
        ]) + "\n\n";
        var handler = new FakeHandler(sse);
        var provider = new ChatCompletionsProvider(
            new ChatCompletionsOptions { BaseUrl = new Uri("http://localhost:11434/v1"), Model = "qwen-vl" },
            new HttpClient(handler));

        var tool = new ToolSpec("invoke", "Press", JsonDocument.Parse("""{"type":"object","properties":{"id":{"type":"integer"}},"required":["id"]}""").RootElement);
        var session = provider.StartSession("sys", [tool]);
        session.AddUser("hi", [0xFF, 0xD8, 0xFF]);

        var events = new List<ModelEvent>();
        await foreach (var e in session.StreamTurnAsync(default))
        {
            events.Add(e);
        }

        var calls = events.OfType<ToolCallReady>().Select(t => t.Call).ToList();
        Assert.Equal(["call_a", "call_b"], calls.Select(c => c.Id));
        Assert.Equal(7, calls[0].Input.GetProperty("id").GetInt32());
        var end = Assert.Single(events.OfType<TurnEnded>());
        Assert.Equal(StopKind.ToolUse, end.Stop);
        Assert.Equal(10, end.InputTokens);

        // First call must be emitted before the second one starts streaming (run-as-soon-as-ready).
        Assert.True(events.FindIndex(e => e is ToolCallReady { Call.Id: "call_a" }) < events.FindIndex(e => e is ToolCallReady { Call.Id: "call_b" }));

        session.AddToolResults([new ToolResult("call_a", "invoked"), new ToolResult("call_b", "ok", ImageJpeg: [1, 2, 3])], "<screen>…</screen>");
        await foreach (var _ in session.StreamTurnAsync(default))
        {
        }

        using var second = JsonDocument.Parse(handler.Bodies[1]);
        var msgs = second.RootElement.GetProperty("messages");
        Assert.Equal("system", msgs[0].GetProperty("role").GetString());
        Assert.Equal(1, msgs[1].GetProperty("content").GetArrayLength()); // older screenshots are dropped: only the newest is sent
        Assert.Equal("image_url", msgs[5].GetProperty("content")[1].GetProperty("type").GetString());
        Assert.Equal("call_a", msgs[2].GetProperty("tool_calls")[0].GetProperty("id").GetString());
        Assert.Equal("tool", msgs[3].GetProperty("role").GetString());
        Assert.Equal("call_b", msgs[4].GetProperty("tool_call_id").GetString());
        Assert.Equal("user", msgs[5].GetProperty("role").GetString());
        Assert.True(second.RootElement.GetProperty("stream").GetBoolean());
        Assert.Equal("integer", second.RootElement.GetProperty("tools")[0].GetProperty("function").GetProperty("parameters").GetProperty("properties").GetProperty("id").GetProperty("type").GetString());
    }
}

public class LocalModelsTests
{
    private sealed class PortHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.RequestUri!.Port switch
            {
                11434 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"object":"list","data":[{"id":"qwen2.5vl:7b"},{"id":"llama3.2:3b"}]}""") }),
                1234 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not json") }),
                8080 => throw new HttpRequestException("connection refused"),
                _ => Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith<HttpResponseMessage>(_ => throw new OperationCanceledException(), TaskScheduler.Default),
            };
    }

    [Fact]
    public async Task Finds_models_and_ignores_dead_or_odd_servers()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var found = await LocalModels.DetectAsync(new HttpClient(new PortHandler()), default);
        Assert.Equal(["qwen2.5vl:7b", "llama3.2:3b"], found.Select(m => m.Model));
        Assert.All(found, m => Assert.Equal("Ollama", m.Server));
        Assert.Equal("http://localhost:11434/v1", found[0].BaseUrl.ToString().TrimEnd('/'));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), "a hanging server must not stall detection");
    }
}
