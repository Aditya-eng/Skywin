using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Skywin.Core.Models;

namespace Skywin.Providers;

/// <summary>Settings for <see cref="ChatCompletionsProvider"/>.</summary>
public sealed record ChatCompletionsOptions
{
    /// <summary>API base, e.g. <c>http://localhost:11434/v1</c> (Ollama) or <c>https://openrouter.ai/api/v1</c>.</summary>
    public required Uri BaseUrl { get; init; }

    /// <summary>Model name as the server knows it.</summary>
    public required string Model { get; init; }

    /// <summary>Bearer key; null for local servers that need none.</summary>
    public string? ApiKey { get; init; }

    /// <summary>Whether to send screenshots. Turn off for text-only models.</summary>
    public bool SupportsImages { get; init; } = true;

    /// <summary>Output cap per turn.</summary>
    public int MaxTokens { get; init; } = 4096;
}

/// <summary>
/// Any server that speaks the OpenAI Chat Completions streaming format: hosted gateways and
/// local runtimes (Ollama, LM Studio, llama.cpp server, vLLM). Plain HttpClient, no SDK.
/// </summary>
public sealed class ChatCompletionsProvider : IModelProvider
{
    private readonly HttpClient _http;
    private readonly ChatCompletionsOptions _options;

    /// <summary>Creates the provider. Pass an <see cref="HttpClient"/> to share or fake the transport.</summary>
    public ChatCompletionsProvider(ChatCompletionsOptions options, HttpClient? http = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    }

    /// <inheritdoc />
    public string Name => $"{_options.BaseUrl.Host} {_options.Model}";

    /// <inheritdoc />
    public bool SupportsImages => _options.SupportsImages;

    /// <inheritdoc />
    public IModelSession StartSession(string systemPrompt, IReadOnlyList<ToolSpec> tools) =>
        new Session(this, systemPrompt, tools);

    private sealed class Session : IModelSession
    {
        private readonly ChatCompletionsProvider _owner;
        private readonly JsonArray _messages = [];
        private readonly JsonArray _tools = [];

        public Session(ChatCompletionsProvider owner, string systemPrompt, IReadOnlyList<ToolSpec> tools)
        {
            _owner = owner;
            _messages.Add(new JsonObject { ["role"] = "system", ["content"] = systemPrompt });
            foreach (var t in tools)
            {
                _tools.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = t.Name,
                        ["description"] = t.Description,
                        ["parameters"] = JsonNode.Parse(t.InputSchema.GetRawText()),
                    },
                });
            }
        }

        public void AddUser(string text, byte[]? imageJpeg = null) => _messages.Add(UserMessage(text, imageJpeg));

        /// <summary>
        /// Sends the request. Rate limits (429) and overload (503) are waited out, for as long as the
        /// server asks (capped), a few times: free tiers limit tokens per minute, and a long task
        /// on a big web page reaches that within a minute. A daily quota is reported at once.
        /// </summary>
        private async Task<HttpResponseMessage> SendWithRetryAsync(string json, CancellationToken cancellationToken)
        {
            var waited = TimeSpan.Zero;
            for (var attempt = 0; ; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_owner._options.BaseUrl.ToString().TrimEnd('/') + "/chat/completions"))
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
                if (_owner._options.ApiKey is { Length: > 0 } key)
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                }

                var response = await _owner._http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    return response;
                }

                var error = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                var delay = RateLimit.RetryDelay(status, error, response.Headers.RetryAfter?.Delta, attempt);
                response.Dispose();
                if (delay is not { } d || waited + d > RateLimit.MaxTotalWait)
                {
                    throw new HttpRequestException(RateLimit.Describe(status, _owner.Name, error));
                }

                waited += d;
                RateLimit.Waiting?.Invoke(d);
                await Task.Delay(d, cancellationToken).ConfigureAwait(false);
            }
        }

        public void AddToolResults(IReadOnlyList<ToolResult> results, string? followUpText = null)
        {
            // Tool messages carry text only in this format; screenshots ride along in one user message after them.
            byte[]? lastImage = null;
            foreach (var r in results)
            {
                _messages.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = r.CallId,
                    ["content"] = r.IsError ? "ERROR: " + r.Text : r.Text,
                });
                lastImage = r.ImageJpeg ?? lastImage;
            }

            if (followUpText is not null || (lastImage is not null && _owner.SupportsImages))
            {
                _messages.Add(UserMessage(followUpText ?? "Screen after the actions above.", lastImage));
            }
        }

        public async IAsyncEnumerable<ModelEvent> StreamTurnAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ScreenHistory.Elide(_messages);
            var body = new JsonObject
            {
                ["model"] = _owner._options.Model,
                ["messages"] = _messages.DeepClone(),
                ["stream"] = true,
                ["stream_options"] = new JsonObject { ["include_usage"] = true },
                ["max_tokens"] = _owner._options.MaxTokens,
            };
            if (_tools.Count > 0)
            {
                body["tools"] = _tools.DeepClone();
            }

            var json = body.ToJsonString();
            using var response = await SendWithRetryAsync(json, cancellationToken).ConfigureAwait(false);

            var acc = new ChatStreamAccumulator();
            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal))
                {
                    continue;
                }

                var data = line[5..].Trim();
                if (data == "[DONE]")
                {
                    break;
                }

                foreach (var e in acc.Apply(JsonDocument.Parse(data).RootElement))
                {
                    yield return e;
                }
            }

            foreach (var e in acc.Finish())
            {
                yield return e;
            }

            _messages.Add(acc.AssistantMessage());
            yield return new TurnEnded(acc.Stop, acc.FinishReason, acc.InputTokens, acc.OutputTokens);
        }

        private JsonObject UserMessage(string text, byte[]? imageJpeg)
        {
            if (imageJpeg is null || !_owner.SupportsImages)
            {
                return new JsonObject { ["role"] = "user", ["content"] = text };
            }

            return new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray
                {
                    new JsonObject { ["type"] = "text", ["text"] = text },
                    new JsonObject
                    {
                        ["type"] = "image_url",
                        ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(imageJpeg) },
                    },
                },
            };
        }
    }
}

/// <summary>Folds Chat Completions stream chunks into text, tool calls and the final assistant message.</summary>
internal sealed class ChatStreamAccumulator
{
    private readonly StringBuilder _text = new();
    private readonly SortedDictionary<int, (string Id, string Name, StringBuilder Args)> _calls = [];
    private int _emittedUpTo = -1;

    public string? FinishReason { get; private set; }

    public int InputTokens { get; private set; }

    public int OutputTokens { get; private set; }

    public StopKind Stop => FinishReason switch
    {
        "tool_calls" or "function_call" => StopKind.ToolUse,
        "length" => StopKind.MaxTokens,
        "content_filter" => StopKind.Refusal,
        "stop" => _calls.Count > 0 ? StopKind.ToolUse : StopKind.EndTurn,
        _ => _calls.Count > 0 ? StopKind.ToolUse : StopKind.Other,
    };

    public IEnumerable<ModelEvent> Apply(JsonElement chunk)
    {
        if (chunk.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            InputTokens = usage.TryGetProperty("prompt_tokens", out var p) ? p.GetInt32() : InputTokens;
            OutputTokens = usage.TryGetProperty("completion_tokens", out var c) ? c.GetInt32() : OutputTokens;
        }

        if (!chunk.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
        {
            yield break;
        }

        var choice = choices[0];
        if (choice.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String)
        {
            FinishReason = fr.GetString();
        }

        if (!choice.TryGetProperty("delta", out var delta))
        {
            yield break;
        }

        if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String && content.GetString() is { Length: > 0 } text)
        {
            _text.Append(text);
            yield return new TextDelta(text);
        }

        if (!delta.TryGetProperty("tool_calls", out var toolCalls))
        {
            yield break;
        }

        foreach (var tc in toolCalls.EnumerateArray())
        {
            var index = tc.TryGetProperty("index", out var ix) ? ix.GetInt32() : _calls.Count;

            // A new index means every earlier call has finished streaming: run them now.
            foreach (var e in EmitBefore(index))
            {
                yield return e;
            }

            if (!_calls.TryGetValue(index, out var call))
            {
                call = ($"call_{index}", string.Empty, new StringBuilder());
            }

            if (tc.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } idText)
            {
                call.Id = idText;
            }

            if (tc.TryGetProperty("function", out var fn))
            {
                if (fn.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } n)
                {
                    call.Name = n;
                }

                if (fn.TryGetProperty("arguments", out var args) && args.GetString() is { } a)
                {
                    call.Args.Append(a);
                }
            }

            _calls[index] = call;
        }
    }

    public IEnumerable<ModelEvent> Finish() => EmitBefore(int.MaxValue);

    public JsonObject AssistantMessage()
    {
        var msg = new JsonObject { ["role"] = "assistant", ["content"] = _text.Length > 0 ? _text.ToString() : null };
        if (_calls.Count > 0)
        {
            var arr = new JsonArray();
            foreach (var (_, c) in _calls)
            {
                arr.Add(new JsonObject
                {
                    ["id"] = c.Id,
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Args.ToString() },
                });
            }

            msg["tool_calls"] = arr;
        }

        return msg;
    }

    private IEnumerable<ModelEvent> EmitBefore(int index)
    {
        foreach (var (i, c) in _calls)
        {
            if (i > _emittedUpTo && i < index)
            {
                _emittedUpTo = i;
                var input = ContentBlockAccumulator.ParseInput(c.Args.ToString());
                yield return new ToolCallReady(new ToolCall(c.Id, c.Name, JsonSerializer.SerializeToElement(input)));
            }
        }
    }
}
