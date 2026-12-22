using PrismRag.Abstractions.Models;

namespace PrismRag.Testing.Models;

/// <summary>
/// A model provider for tests, registered by the in-memory plugin as <c>unreachable</c>: it ships no presets and every
/// call fails, as a provider does whose network is down, so that a test can see how the platform reports it.
/// </summary>
public sealed class UnreachableModelProvider : IModelProviderPlugin
{
    /// <summary>The provider's id.</summary>
    public const string ProviderId = "unreachable";

    /// <inheritdoc />
    public ModelProviderDescriptor Descriptor { get; } = new()
    {
        Id = ProviderId,
        DisplayName = "Unreachable models (testing)",
        Capabilities = ModelCapabilities.Chat,
    };

    /// <inheritdoc />
    public Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken cancellationToken) =>
        throw new HttpRequestException("No route to host.");

    /// <inheritdoc />
    public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken cancellationToken) =>
        throw new HttpRequestException("No route to host.");
}
