using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Sandbox.Container;
using Prism.Agents.Security;

namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-2.6: every outbound call of the source projects goes through the outbound guard and has a timeout (design 06, section 8; SEC-11,
/// NFR-REL-3). No source project makes an HTTP client, a handler or a client socket but the guard (src/Prism.Agents/Net), and the banned-symbol
/// file makes the analyzer refuse each of their constructors elsewhere; every guarded client has the guard's finite timeout; the one other
/// outbound connection, to the container engine, which is the operator's endpoint, has a timeout of its own.</summary>
[Trait("Category", "Unit")]
public sealed class TimeoutCoverageTests
{
    private static readonly string GuardFolder = Path.Combine("src", "Prism.Agents", "Net") + Path.DirectorySeparatorChar;

    private static readonly (string Pattern, string What)[] Outbound =
    [
        ("new HttpClient(", "makes an HTTP client"), ("new HttpClient ", "makes an HTTP client"), ("new SocketsHttpHandler", "makes a handler"),
        ("new HttpClientHandler", "makes a handler"), ("new Socket(", "opens a socket"), ("new TcpClient", "opens a socket"), ("new UdpClient", "opens a socket"),
        ("IHttpClientFactory", "takes a client from the host's factory, outside the guard"),
    ];

    [Fact]
    public void Only_the_outbound_guard_makes_an_HTTP_client_a_handler_or_a_client_socket()
    {
        SolutionModel.SourceProjects.SelectMany(SolutionModel.SourceFiles).SelectMany(Violations).Should().BeEmpty();
        Violations(Path.Combine(SolutionModel.Root, "src", "Prism.Agents.Tools", "Http.cs"), "var c = new HttpClient();").Should().ContainSingle("a tool may not make its own client");
        Violations(Path.Combine(SolutionModel.Root, GuardFolder, "Guard.cs"), "new SocketsHttpHandler()").Should().BeEmpty("the guard may");
    }

    [Fact]
    public void The_banned_symbol_file_refuses_every_constructor_of_a_client_a_handler_and_a_client_socket()
    {
        var banned = File.ReadAllLines(Path.Combine(SolutionModel.Root, "BannedSymbols.txt"));
        foreach (var symbol in new[]
        {
            "M:System.Net.Http.HttpClient.#ctor;", "M:System.Net.Http.HttpClient.#ctor(System.Net.Http.HttpMessageHandler);",
            "M:System.Net.Http.HttpClient.#ctor(System.Net.Http.HttpMessageHandler,System.Boolean);", "M:System.Net.Http.SocketsHttpHandler.#ctor;",
            "M:System.Net.Http.HttpClientHandler.#ctor;", "M:System.Net.Sockets.Socket.#ctor(System.Net.Sockets.SocketType,System.Net.Sockets.ProtocolType);",
            "M:System.Net.Sockets.Socket.#ctor(System.Net.Sockets.AddressFamily,System.Net.Sockets.SocketType,System.Net.Sockets.ProtocolType);",
            "T:System.Net.Sockets.TcpClient;", "T:System.Net.Sockets.UdpClient;",
        })
        {
            banned.Should().Contain(l => l.StartsWith(symbol, StringComparison.Ordinal), $"the analyzer refuses {symbol.TrimEnd(';')} outside the guard");
        }
    }

    [Fact]
    public void Every_guarded_client_has_the_guards_finite_timeout()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents(o => o.Http.Outbound.Timeout = TimeSpan.FromSeconds(17));
        using var provider = services.BuildServiceProvider();
        using var client = provider.GetRequiredService<IGuardedHttpClientFactory>().CreateClient("timeout");
        client.Timeout.Should().Be(TimeSpan.FromSeconds(17));
        new OutboundHttpOptions().Timeout.Should().BeGreaterThan(TimeSpan.Zero).And.BeLessThanOrEqualTo(TimeSpan.FromMinutes(10)).And.NotBe(Timeout.InfiniteTimeSpan);
    }

    [Fact]
    public void The_container_engines_client_has_a_timeout()
    {
        var provider = File.ReadAllText(Path.Combine(SolutionModel.Root, "src", "Prism.Agents.Sandbox.Container", "ContainerSandboxProvider.cs"));
        provider.Should().Contain("new DockerClientBuilder().WithTimeout(options.EngineTimeout)");
        new ContainerSandboxOptions().EngineTimeout.Should().BeGreaterThan(TimeSpan.Zero);
        SolutionModel.SourceProjects.SelectMany(SolutionModel.SourceFiles).Where(f => File.ReadAllText(f).Contains("new DockerClientBuilder()", StringComparison.Ordinal))
            .Should().OnlyContain(f => File.ReadAllText(f).Contains("new DockerClientBuilder().WithTimeout(", StringComparison.Ordinal));
    }

    private static IEnumerable<string> Violations(string file) => Violations(file, File.ReadAllText(file));

    private static IEnumerable<string> Violations(string file, string text)
    {
        if (Path.GetRelativePath(SolutionModel.Root, file).StartsWith(GuardFolder, StringComparison.Ordinal))
        {
            yield break;
        }

        foreach (var (pattern, what) in Outbound.Where(o => text.Contains(o.Pattern, StringComparison.Ordinal)))
        {
            yield return $"{Path.GetRelativePath(SolutionModel.Root, file)} {what} ({pattern})";
        }
    }
}
