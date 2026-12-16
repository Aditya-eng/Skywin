using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using Skywin.Core.Models;

namespace Skywin.Providers;

/// <summary>Settings for <see cref="AnthropicProvider"/>.</summary>
public sealed record AnthropicOptions
{
    /// <summary>Model id.</summary>
    public string Model { get; init; } = "claude-opus-5-5";

    /// <summary>Effort level: low, medium, high, xhigh or max. Lower is faster.</summary>
    public string Effort { get; init; } = "medium";

    /// <summary>Output cap per turn (streaming, so large values are fine).</summary>
    public int MaxTokens { get; init; } = 16000;

    /// <summary>API key. Null uses the SDK's default credential lookup (ANTHROPIC_API_KEY, ant auth login profile).</summary>
    public string? ApiKey { get; init; }
}

/// <summary>
/// Claude via the official Anthropic SDK (beta Messages endpoint): streaming, adaptive thinking,
/// prompt caching, server-side refusal fallbacks, and eager tool-input streaming.
/// </summary>
public sealed class AnthropicProvider : IModelProvider
{
    private const string FallbackBeta = "server-side-fallback-2026-07-01";
    private readonly AnthropicClient _client;
    private readonly AnthropicOptions _options;

    /// <summary>Creates the provider.</summary>
    public AnthropicProvider(AnthropicOptions? options = null)
    {
        _options = options ?? new AnthropicOptions();
        _client = _options.ApiKey is { Length: > 0 } key ? new AnthropicClient { ApiKey = key } : new AnthropicClient();
    }

    /// <inheritdoc />
    public string Name => $"Anthropic {_options.Model}";

    /// <inheritdoc />
    public bool SupportsImages => true;

    /// <inheritdoc />
    public IModelSession StartSession(string systemPrompt, IReadOnlyList<ToolSpec> tools) =>
        new Session(_client, _options, systemPrompt, tools);

    private sealed class Session(AnthropicClient client, AnthropicOptions options, string systemPrompt, IReadOnlyList<ToolSpec> tools) : IModelSession
    {
        private readonly List<BetaMessageParam> _messages = [];
        private readonly List<BetaToolUnion> _tools = tools.Select(ToTool).ToList();

        public void AddUser(string text, byte[]? imageJpeg = null) =>
            _messages.Add(new BetaUserMessageParam { Content = Blocks(WireBlocks.User(text, imageJpeg)) });

        public void AddToolResults(IReadOnlyList<ToolResult> results, string? followUpText = null) =>
            _messages.Add(new BetaUserMessageParam { Content = Blocks(WireBlocks.ToolResults(results, followUpText)) });

        public async IAsyncEnumerable<ModelEvent> StreamTurnAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var parameters = new MessageCreateParams
            {
                Model = options.Model,
                MaxTokens = options.MaxTokens,
                Betas = [FallbackBeta],
                Fallbacks = new Default(), // "default": re-serve a refused turn on the recommended fallback model
                Thinking = new BetaThinkingConfigAdaptive(),
                OutputConfig = new BetaOutputConfig { Effort = options.Effort },
                CacheControl = new BetaCacheControlEphemeral(),
                System = new List<BetaTextBlockParam> { new() { Text = systemPrompt } },
                Tools = _tools,
                Messages = _messages,
            };

            var acc = new ContentBlockAccumulator();
            await foreach (var evt in client.Beta.Messages.CreateStreaming(parameters, cancellationToken).ConfigureAwait(false))
            {
                var (text, toolUse) = acc.Apply(evt.Json);
                if (text is { Length: > 0 })
                {
                    yield return new TextDelta(text);
                }

                if (toolUse is not null)
                {
                    yield return new ToolCallReady(new ToolCall(
                        toolUse["id"]!.GetValue<string>(),
                        toolUse["name"]!.GetValue<string>(),
                        JsonSerializer.SerializeToElement(toolUse["input"])));
                }
            }

            // Echo the assistant turn back exactly as produced.
            _messages.Add(new BetaAssistantMessageParam
            {
                Content = acc.Blocks.Select(b => new BetaContentBlockParam(JsonSerializer.SerializeToElement(b))).ToList(),
            });

            yield return new TurnEnded(WireBlocks.MapStop(acc.StopReason), acc.StopReason, acc.InputTokens, acc.OutputTokens);
        }

        private static List<BetaContentBlockParam> Blocks(IEnumerable<JsonObject> wire) =>
            wire.Select(b => new BetaContentBlockParam(JsonSerializer.SerializeToElement(b))).ToList();

        private static BetaToolUnion ToTool(ToolSpec spec)
        {
            var props = new Dictionary<string, JsonElement>();
            if (spec.InputSchema.TryGetProperty("properties", out var p))
            {
                foreach (var prop in p.EnumerateObject())
                {
                    props[prop.Name] = prop.Value.Clone();
                }
            }

            var required = spec.InputSchema.TryGetProperty("required", out var r)
                ? r.EnumerateArray().Select(x => x.GetString()!).ToList()
                : [];

            return new BetaTool
            {
                Name = spec.Name,
                Description = spec.Description,
                InputSchema = new InputSchema { Properties = props, Required = required },
                EagerInputStreaming = true,
            };
        }
    }
}
