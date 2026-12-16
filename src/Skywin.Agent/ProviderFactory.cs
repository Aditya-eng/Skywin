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
                    ApiKey = key ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY"),
                    SupportsImages = settings.Images,
                });

            default:
                throw new InvalidOperationException($"Unknown provider \"{settings.Provider}\".");
        }
    }
}
