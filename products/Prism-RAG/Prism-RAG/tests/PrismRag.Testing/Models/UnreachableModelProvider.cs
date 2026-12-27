using Microsoft.Extensions.AI;
using Gateway = Prism.Gateway;
using Providers = Prism.Gateway.Providers;

namespace PrismRag.Testing.Models;

/// <summary>A provider of Prism Gateway whose connections cannot be reached (C2.3): every call fails with no route to its host.</summary>
public sealed class UnreachableModelProvider : Providers.IChatModelProvider
{
    /// <summary>The provider's id.</summary>
    public const string ProviderId = "unreachable";

    /// <inheritdoc />
    public string Id => ProviderId;

    /// <inheritdoc />
    public IReadOnlySet<Gateway.ModelKind> Kinds { get; } = new HashSet<Gateway.ModelKind> { Gateway.ModelKind.Chat };

    /// <inheritdoc />
    public Providers.ConnectionSchema Schema { get; } = new([], CredentialRequired: false, new Uri("https://unreachable.invalid/"));

    /// <inheritdoc />
    public IReadOnlyList<Gateway.ModelDescriptor> DescribeKnownModels(string connection) => [];

    /// <inheritdoc />
    public ValueTask<Gateway.ModelDescriptor?> DescribeAsync(Providers.ConnectionContext connection, string model, CancellationToken ct) =>
        throw new HttpRequestException("No route to host.");

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<string>> ListModelsAsync(Providers.ConnectionContext connection, CancellationToken ct) =>
        throw new HttpRequestException("No route to host.");

    /// <inheritdoc />
    public ValueTask<Gateway.ConnectionCheck> CheckAsync(Providers.ConnectionContext connection, CancellationToken ct) =>
        throw new HttpRequestException("No route to host.");

    /// <inheritdoc />
    public IChatClient CreateChatClient(Providers.ConnectionContext connection, Gateway.ModelDescriptor model) =>
        throw new HttpRequestException("No route to host.");
}
