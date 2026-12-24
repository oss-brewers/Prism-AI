using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Conformance.Tools;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Tools.Tests;

/// <summary>A scripted web behind a guarded factory: every client it makes is "through the guard", serves the pages it was given, and records
/// each request. A page can answer from another address, as a redirect the guard followed would.</summary>
internal sealed class ScriptedWeb : IGuardedHttpClientFactory
{
    private readonly ConcurrentDictionary<string, (string Body, string MediaType, Uri? FinalUri)> _pages = new(StringComparer.Ordinal);

    public ConcurrentQueue<ToolKitRequest> Requests { get; } = new();

    public OutboundHttpOptions Options { get; } = new();

    public ScriptedWeb Page(string url, string body, string mediaType = "text/html", string? redirectedTo = null)
    {
        _pages[url] = (body, mediaType, redirectedTo is null ? null : new Uri(redirectedTo));
        return this;
    }

    public HttpClient CreateClient(string purpose) => new(new Handler(this), disposeHandler: true);

    private sealed class Handler(ScriptedWeb web) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            web.Requests.Enqueue(new ToolKitRequest(request.RequestUri!, ThroughGuard: true));
            if (!web._pages.TryGetValue(request.RequestUri!.ToString(), out var page))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request, Content = new StringContent("not found", Encoding.UTF8, "text/plain") });
            }

            if (page.FinalUri is { } final)
            {
                request.RequestUri = final;
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(page.Body, Encoding.UTF8, page.MediaType) });
        }
    }
}

/// <summary>Calls a built-in tool as the tool pipeline does: with its <see cref="ToolContext"/> bound into the arguments' context.</summary>
internal static class ToolCalls
{
    public static readonly TenantId Acme = new("acme");

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static ToolContext Context(IServiceProvider services, TenantId? tenant = null, RunId? run = null, SessionId? session = null) => new()
    {
        Tenant = tenant ?? Acme,
        Session = session ?? SessionId.New(TimeProvider.System),
        Run = run ?? RunId.New(TimeProvider.System),
        Agent = "assistant",
        Step = 0,
        CallId = "c-" + Guid.NewGuid().ToString("N"),
        Logger = NullLogger.Instance,
        Services = services,
    };

    public static async Task<object?> CallAsync(IToolProvider provider, string tool, ToolContext context, params (string Name, object? Value)[] arguments)
    {
        var functions = await provider.CreateToolsAsync(new ToolActivationContext(context.Tenant, context.Run, context.Agent, null, context.Services), Ct);
        var function = functions.Single(f => f.Name == tool);
        var bound = new AIFunctionArguments(arguments.ToDictionary(a => a.Name, a => a.Value, StringComparer.Ordinal))
        {
            Services = context.Services,
            Context = new Dictionary<object, object?> { [typeof(ToolContext)] = context },
        };
        return await function.InvokeAsync(bound, Ct);
    }

    /// <summary>The host's services with the in-memory stores of the core, a substitute audit writer where given, and a web where given.</summary>
    public static ServiceProvider Services(IGuardedHttpClientFactory? web = null, Audit.IAuditWriter? audit = null)
    {
        var services = new ServiceCollection();
        services.AddPrismAgents();
        if (web is not null)
        {
            services.AddSingleton(web);
        }

        if (audit is not null)
        {
            services.AddSingleton(audit);
        }

        return services.BuildServiceProvider();
    }
}
