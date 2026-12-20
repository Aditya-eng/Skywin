using Skywin.Core;
using Skywin.Core.Models;
using Skywin.Providers;

namespace Skywin.Agent;

/// <summary>Builds the model provider the settings ask for.</summary>
public static class ProviderFactory
{
    /// <summary>Creates a provider. Throws <see cref="InvalidOperationException"/> with a user-facing message when misconfigured.</summary>
    public static IModelProvider Create(SkywinSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var key = CredentialStore.Read(CredentialStore.TargetFor(settings.Provider));
        switch (settings.Provider)
        {
            case "anthropic":
                // No stored key: the SDK falls back to ANTHROPIC_API_KEY or an `ant auth login` profile.
                return new AnthropicProvider(new AnthropicOptions { Model = settings.Model, Effort = settings.Effort, ApiKey = key });

            case "openai-compatible":
                if (!Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var baseUrl))
                {
                    throw new InvalidOperationException("Set a base URL in Settings, e.g. http://localhost:11434/v1 for Ollama.");
                }

                return new ChatCompletionsProvider(new ChatCompletionsOptions
                {
                    BaseUrl = baseUrl,
                    Model = settings.Model,
                    // Gemini: one key serves step mode and live mode, whichever box it was entered in.
                    ApiKey = key
                        ?? (IsGemini(settings) ? CredentialStore.Read(GeminiTarget) ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY") : null)
                        ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY"),
                    SupportsImages = settings.Images,
                });

            default:
                throw new InvalidOperationException($"Unknown provider \"{settings.Provider}\".");
        }
    }

    /// <summary>Credential Manager target for the Gemini key used by live mode.</summary>
    public const string GeminiTarget = "Skywin:gemini";

    /// <summary>
    /// The Gemini API key for live mode: the stored Gemini key, then GEMINI_API_KEY, then the
    /// OpenAI-compatible key when that provider points at Gemini. Null when there is none.
    /// </summary>
    public static string? GeminiKey(SkywinSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return CredentialStore.Read(GeminiTarget)
            ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY")
            ?? (IsGemini(settings)
                ? CredentialStore.Read(CredentialStore.TargetFor("openai-compatible")) ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY")
                : null);
    }

    /// <summary>True when step mode talks to Google's Gemini endpoint.</summary>
    public static bool IsGemini(SkywinSettings settings) =>
        settings?.Provider == "openai-compatible"
        && settings.BaseUrl?.Contains("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase) == true;
}
