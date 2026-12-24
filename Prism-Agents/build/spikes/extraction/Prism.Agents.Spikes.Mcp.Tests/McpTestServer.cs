using System.ComponentModel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;

// Lifted from Prism-RAG tests/PrismRag.Testing.ApiHost/McpTestServer.cs; only the namespace changed.
namespace Prism.Agents.Spikes.Mcp.Tests;

/// <summary>
/// An MCP server in the test process, over Streamable HTTP on loopback: tools <c>echo</c>, <c>add</c>, <c>slow</c> and
/// <c>fail</c>, and <c>header</c>, which returns the <c>Authorization</c> header the call was sent with. It keeps
/// sessions, as most servers do, so that a tool added later is announced to the connected clients.
/// </summary>
public sealed class McpTestServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly McpServerPrimitiveCollection<McpServerTool> _tools;

    private McpTestServer(WebApplication app, McpServerPrimitiveCollection<McpServerTool> tools)
    {
        _app = app;
        _tools = tools;
    }

    /// <summary>The server's MCP endpoint.</summary>
    public Uri Endpoint { get; private set; } = null!;

    /// <summary>The <c>Authorization</c> header of the last request.</summary>
    public string Authorization { get; private set; } = string.Empty;

    /// <summary>Starts a server on a free port.</summary>
    public static async Task<McpTestServer> StartAsync(CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var tools = new McpServerPrimitiveCollection<McpServerTool>();
        builder.Services.AddMcpServer(options => options.ToolCollection = tools).WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateful);
        var app = builder.Build();
        var server = new McpTestServer(app, tools);
        foreach (var tool in Tools(server))
        {
            tools.Add(tool);
        }

        app.Use(async (context, next) =>
        {
            if (context.Request.Method == "POST")
            {
                server.Authorization = context.Request.Headers.Authorization.ToString();
            }

            await next(context);
        });
        app.MapMcp("/mcp");
        await app.StartAsync(cancellationToken);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        server.Endpoint = new Uri(address.TrimEnd('/') + "/mcp");
        return server;
    }

    /// <summary>Adds a tool, which the server announces to its clients.</summary>
    public void AddTool(string name, string answer) =>
        _tools.Add(McpServerTool.Create(() => answer, new McpServerToolCreateOptions { Name = name, Description = $"Answers {answer}." }));

    /// <summary>Stops the server.</summary>
    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private static IEnumerable<McpServerTool> Tools(McpTestServer server) =>
    [
        McpServerTool.Create(([Description("The text.")] string text) => text, new McpServerToolCreateOptions { Name = "echo", Description = "Echoes the text." }),
        McpServerTool.Create(([Description("A number.")] int a, [Description("Another.")] int b) => a + b, new McpServerToolCreateOptions { Name = "add", Description = "Adds two numbers." }),
        McpServerTool.Create(async ([Description("How long to wait, in milliseconds.")] int milliseconds, CancellationToken cancellationToken) =>
        {
            await Task.Delay(milliseconds, cancellationToken);
            return "late";
        }, new McpServerToolCreateOptions { Name = "slow", Description = "Answers after a while." }),
        McpServerTool.Create(string () => throw new McpException("The tool broke."), new McpServerToolCreateOptions { Name = "fail", Description = "Always fails." }),
        McpServerTool.Create(() => server.Authorization, new McpServerToolCreateOptions { Name = "header", Description = "Returns the Authorization header." }),
    ];
}
