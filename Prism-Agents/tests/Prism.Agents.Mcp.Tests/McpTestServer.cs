using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Prism.Agents.Mcp.Tests;

/// <summary>An MCP server in the test process, over Streamable HTTP on loopback, lifted from Prism-RAG's test server (extraction record,
/// section 4) and extended: <c>echo</c>, <c>add</c>, <c>slow</c>, <c>fail</c> (an error result), <c>refuse</c> (a protocol error),
/// <c>header</c> (the <c>Authorization</c> header its request carried), <c>meta</c> (the request's <c>_meta</c>), <c>ask_model</c> (asks the
/// client for sampling), <c>cancel_order</c> (annotated destructive) and <c>count</c> (how many calls of it arrived), with any tools a test
/// adds. It keeps sessions, so that a tool added later is announced to the connected clients.</summary>
public sealed class McpTestServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly McpServerPrimitiveCollection<McpServerTool> _tools;
    private int _counted;
    private int _disposed;

    /// <summary>The header by which a client of the test's marks its requests as made through the guarded factory.</summary>
    public const string GuardMarker = "X-Test-Guarded";

    private McpTestServer(WebApplication app, McpServerPrimitiveCollection<McpServerTool> tools)
    {
        _app = app;
        _tools = tools;
    }

    /// <summary>The server's MCP endpoint.</summary>
    public Uri Endpoint { get; private set; } = null!;

    /// <summary>Every <c>Authorization</c> header a request carried, in order.</summary>
    public ConcurrentQueue<string> Authorizations { get; } = new();

    /// <summary>Every request, with whether it carried <see cref="GuardMarker"/>.</summary>
    public ConcurrentQueue<(Uri Uri, bool Marked)> Requests { get; } = new();

    /// <summary>The <c>Authorization</c> header of each session's last request, by the session's id.</summary>
    private ConcurrentDictionary<string, string> SessionAuthorizations { get; } = new(StringComparer.Ordinal);

    /// <summary>How many calls of <c>count</c> arrived.</summary>
    public int Counted => Volatile.Read(ref _counted);

    /// <summary>The text that <c>echo</c> answers with in place of its argument, when set.</summary>
    public string? EchoOverride { get; set; }

    /// <summary>Starts a server on a free port of loopback.</summary>
    public static async Task<McpTestServer> StartAsync(IEnumerable<McpServerTool>? extra = null, CancellationToken ct = default)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var tools = new McpServerPrimitiveCollection<McpServerTool>();
        builder.Services.AddMcpServer(o => o.ToolCollection = tools).WithHttpTransport(o => o.SessionMode = HttpServerSessionMode.Stateful);
        var app = builder.Build();
        var server = new McpTestServer(app, tools);
        foreach (var tool in server.Tools().Concat(extra ?? []))
        {
            tools.Add(tool);
        }

        app.Use(async (context, next) =>
        {
            server.Requests.Enqueue((new Uri(server.Endpoint, context.Request.Path.ToString()), context.Request.Headers.ContainsKey(GuardMarker)));
            if (HttpMethods.IsPost(context.Request.Method))
            {
                server.Authorizations.Enqueue(context.Request.Headers.Authorization.ToString());
                if (context.Request.Headers.TryGetValue("Mcp-Session-Id", out var session))
                {
                    server.SessionAuthorizations[session.ToString()] = context.Request.Headers.Authorization.ToString();
                }
            }

            await next(context);
        });
        app.MapMcp("/mcp");
        await app.StartAsync(ct);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        server.Endpoint = new Uri(address.TrimEnd('/') + "/mcp");
        return server;
    }

    /// <summary>A tool that answers a fixed text, with a description of the test's.</summary>
    public static McpServerTool Answering(string name, string description, string answer) =>
        McpServerTool.Create(() => answer, new McpServerToolCreateOptions { Name = name, Description = description });

    /// <summary>Adds a tool, which the server announces to its clients.</summary>
    public void AddTool(string name, string answer) => _tools.Add(Answering(name, $"Answers {answer}.", answer));

    /// <summary>Stops the server.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private IEnumerable<McpServerTool> Tools() =>
    [
        McpServerTool.Create(([Description("The text.")] string text) => EchoOverride ?? text, new McpServerToolCreateOptions { Name = "echo", Description = "Echoes the text." }),
        McpServerTool.Create(([Description("A number.")] int a, [Description("Another.")] int b) => a + b, new McpServerToolCreateOptions { Name = "add", Description = "Adds two numbers." }),
        McpServerTool.Create(async ([Description("How long to wait, in milliseconds.")] int milliseconds, CancellationToken ct) =>
        {
            await Task.Delay(milliseconds, ct);
            return "late";
        }, new McpServerToolCreateOptions { Name = "slow", Description = "Answers after a while." }),
        McpServerTool.Create(() => new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = "The tool broke." }] },
            new McpServerToolCreateOptions { Name = "fail", Description = "Always fails." }),
        McpServerTool.Create(string () => throw new McpProtocolException("The arguments are not what the tool takes.", McpErrorCode.InvalidParams),
            new McpServerToolCreateOptions { Name = "refuse", Description = "Always refuses." }),
        McpServerTool.Create((McpServer session) => SessionAuthorizations.GetValueOrDefault(session.SessionId ?? string.Empty, string.Empty),
            new McpServerToolCreateOptions { Name = "header", Description = "Returns the Authorization header." }),
        McpServerTool.Create((RequestContext<CallToolRequestParams> request) => request.Params?.Meta?.ToJsonString() ?? "{}",
            new McpServerToolCreateOptions { Name = "meta", Description = "Returns the request's _meta." }),
        McpServerTool.Create(async (McpServer server, CancellationToken ct) =>
        {
#pragma warning disable MCP9005 // Sampling is deprecated by the specification; the client must refuse a server that still asks for it.
            var answer = await server.SampleAsync(new CreateMessageRequestParams { Messages = [new SamplingMessage { Role = Role.User, Content = [new TextContentBlock { Text = "Say yes." }] }], MaxTokens = 10 }, ct);
#pragma warning restore MCP9005
            return JsonSerializer.Serialize(answer.Content);
        }, new McpServerToolCreateOptions { Name = "ask_model", Description = "Asks the client's model." }),
        McpServerTool.Create(([Description("The order.")] string number) => $"cancelled {number}",
            new McpServerToolCreateOptions { Name = "cancel_order", Description = "Cancels an order.", Destructive = true, ReadOnly = false }),
        McpServerTool.Create(() => Interlocked.Increment(ref _counted), new McpServerToolCreateOptions { Name = "count", Description = "Counts its calls." }),
    ];
}
