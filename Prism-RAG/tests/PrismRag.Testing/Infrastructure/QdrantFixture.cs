using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Xunit;

namespace PrismRag.Testing.Infrastructure;

/// <summary>
/// A Qdrant server in a container, started once for a test class or collection, on the image the deployment pins
/// (document 13 of the implementation plan). Its gRPC port is the one the search plugin calls.
/// </summary>
public class QdrantFixture : IAsyncLifetime
{
    /// <summary>The image the fixture runs.</summary>
    public const string DefaultImage = "qdrant/qdrant:v1.20.0";

    private const int GrpcPort = 6334;
    private const int HttpPort = 6333;

    private readonly IContainer _container = new ContainerBuilder(DefaultImage)
        .WithPortBinding(GrpcPort, assignRandomHostPort: true)
        .WithPortBinding(HttpPort, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(HttpPort).ForPath("/readyz")))
        .Build();

    /// <summary>The address of the gRPC port, once the server has started.</summary>
    public Uri Endpoint => new($"http://{_container.Hostname}:{_container.GetMappedPublicPort(GrpcPort)}");

    /// <inheritdoc />
    public async ValueTask InitializeAsync() => await _container.StartAsync().ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _container.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}
