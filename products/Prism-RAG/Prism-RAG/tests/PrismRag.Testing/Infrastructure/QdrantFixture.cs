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
    public const string DefaultImage = "qdrant/qdrant:v1.20.4";

    private const int GrpcPort = 6334;
    private const int HttpPort = 6333;

    private readonly IContainer _container = new ContainerBuilder(DefaultImage)
        .WithPortBinding(GrpcPort, assignRandomHostPort: true)
        .WithPortBinding(HttpPort, assignRandomHostPort: true)

        // Its warnings and errors go to the test host's output: a server that stopped in the middle of a run left nothing
        // that said why (D-R1-94).
        .WithEnvironment("QDRANT__LOG_LEVEL", "WARN")
        .WithOutputConsumer(Consume.RedirectStdoutAndStderrToConsole())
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
