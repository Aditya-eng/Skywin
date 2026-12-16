using System.Text.Json;

namespace Skywin.Providers;

/// <summary>A model served by a local OpenAI-compatible server.</summary>
/// <param name="Server">Ollama, LM Studio, llama.cpp or vLLM.</param>
/// <param name="BaseUrl">Base URL to put in Settings.</param>
/// <param name="Model">Model id.</param>
public sealed record LocalModel(string Server, Uri BaseUrl, string Model);

/// <summary>Finds local model servers on their default ports (only localhost is probed).</summary>
public static class LocalModels
{
    /// <summary>Default local endpoints.</summary>
    public static IReadOnlyList<(string Server, Uri BaseUrl)> KnownServers { get; } =
    [
        ("Ollama", new Uri("http://localhost:11434/v1")),
        ("LM Studio", new Uri("http://localhost:1234/v1")),
        ("llama.cpp", new Uri("http://localhost:8080/v1")),
        ("vLLM", new Uri("http://localhost:8000/v1")),
    ];

    /// <summary>Asks each known server for its models, in parallel, with a short timeout.</summary>
    public static async Task<IReadOnlyList<LocalModel>> DetectAsync(HttpClient http, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        var probes = KnownServers.Select(async s =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(1500));
            try
            {
                using var response = await http.GetAsync(new Uri(s.BaseUrl + "/models"), timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return [];
                }

                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
                return doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
                    ? data.EnumerateArray()
                        .Select(m => m.TryGetProperty("id", out var id) ? id.GetString() : null)
                        .Where(id => !string.IsNullOrEmpty(id))
                        .Select(id => new LocalModel(s.Server, s.BaseUrl, id!))
                        .ToList()
                    : new List<LocalModel>();
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
            {
                ct.ThrowIfCancellationRequested();
                return [];
            }
        });

        return (await Task.WhenAll(probes).ConfigureAwait(false)).SelectMany(x => x).ToList();
    }
}
