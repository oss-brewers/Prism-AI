using System.ComponentModel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Server;

namespace PrismRag.FrameworkProbe;

/// <summary>
/// The Model Context Protocol behaviour the design relies on: a server that exposes a tool over HTTP, and a
/// client that lists the server's tools as functions an agent can call. The server runs in this process on
/// a loopback port chosen by the system.
/// </summary>
public class McpSmokeTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Client__lists_the_tools_of_a_server__as_functions()
    {
        await using var server = await StartServerAsync();
        await using var client = await ConnectAsync(server);

        var tools = await client.ListToolsAsync(cancellationToken: Cancellation);

        var echo = tools.Should().ContainSingle().Subject;
        echo.Should().BeAssignableTo<AIFunction>();
        echo.Name.Should().Be("echo");
        echo.Description.Should().Be("Returns the text it was given.");
    }

    [Fact]
    public async Task Server__exposes_a_tool_over_the_http_transport__and_the_client_can_call_it()
    {
        await using var server = await StartServerAsync();
        await using var client = await ConnectAsync(server);
        AIFunction echo = (await client.ListToolsAsync(cancellationToken: Cancellation)).Single();

        var result = await echo.InvokeAsync(new AIFunctionArguments { ["text"] = "hello" }, Cancellation);

        result?.ToString().Should().Contain("echo: hello");
    }

    private static async Task<WebApplication> StartServerAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddMcpServer().WithHttpTransport().WithTools<EchoTools>();

        var app = builder.Build();
        app.MapMcp("/mcp");
        await app.StartAsync(Cancellation);
        return app;
    }

    private static Task<McpClient> ConnectAsync(WebApplication server)
    {
        var address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri($"{address}/mcp") });
        return McpClient.CreateAsync(transport, cancellationToken: Cancellation);
    }

    [McpServerToolType]
    private sealed class EchoTools
    {
        [McpServerTool(Name = "echo")]
        [Description("Returns the text it was given.")]
        public static string Echo(string text) => $"echo: {text}";
    }
}
