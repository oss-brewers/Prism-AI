using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Planes;
using Prism.Studio.Planes.Http;

namespace Prism.Studio.Contract.Tests;

/// <summary>The HTTP bindings of the three planes (T12.3) over the components' own APIs, as the contract tier's runtime host serves them with Studio's
/// service tokens verified by its published keys: the same host, the same components and the same agent as <see cref="InProcessBinding"/>, reached
/// over HTTP instead of in process. Every token a call carries is kept, for the identity tests.</summary>
public sealed class HttpBinding : IPlaneBinding
{
    /// <summary>The issuer of the host's service tokens: the design part's address.</summary>
    public const string Issuer = "https://studio.contract";

    private readonly InProcessBinding _host;
    private readonly Lazy<(HttpModelPlane Models, HttpAgentPlane Agents, HttpRunPlane Runs)> _planes;

    public HttpBinding(InProcessBinding host)
    {
        _host = host;
        _planes = new(() =>
        {
            var server = (TestServer)_host.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>();
            Handler = new HttpPlaneHandler(new Recorder(server.CreateHandler(), Calls));
            var tokens = _host.Services.GetRequiredService<IServiceTokenSource>();
            PlaneTransport Transport(string component, string? pathBase) => new(component, new HttpPlaneOptions { Address = new Uri("http://runtime.contract/"), PathBase = pathBase },
                Handler, tokens, TimeProvider.System, NullLogger.Instance);
            return (new HttpModelPlane(Transport(Components.Gateway, null)), new HttpAgentPlane(Transport(Components.Agents, "agents-api")),
                new HttpRunPlane(Transport(Components.Workflow, null)));
        });
    }

    public IModelPlane Models => _planes.Value.Models;

    public IAgentPlane Agents => _planes.Value.Agents;

    public IRunPlane Runs => _planes.Value.Runs;

    /// <summary>The handler the planes call the host through.</summary>
    public HttpPlaneHandler? Handler { get; private set; }

    /// <summary>Every call the planes made: its path and the token it carried.</summary>
    public ConcurrentQueue<(string Path, string? Token)> Calls { get; } = new();

    /// <summary>A client of the host's own routes, with no token of its own.</summary>
    public HttpClient Client()
    {
        _ = _planes.Value;
        return new HttpClient(Handler!.Handler, disposeHandler: false) { BaseAddress = new Uri("http://runtime.contract/") };
    }

    /// <summary>The claims of a token, unverified.</summary>
    public static JsonElement Claims(string token)
    {
        var payload = token.Split('.')[1].Replace('-', '+').Replace('_', '/');
        return JsonElement.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '='))));
    }

    private sealed class Recorder(HttpMessageHandler inner, ConcurrentQueue<(string, string?)> calls) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            calls.Enqueue((request.RequestUri!.AbsolutePath, request.Headers.Authorization?.Parameter));
            return base.SendAsync(request, cancellationToken);
        }
    }
}

[Trait("Category", "Contract")]
public sealed class HttpModelPlaneContract(InProcessBinding host) : ModelPlaneContract
{
    protected override IPlaneBinding Binding { get; } = new HttpBinding(host);
}

[Trait("Category", "Contract")]
public sealed class HttpAgentPlaneContract(InProcessBinding host) : AgentPlaneContract
{
    protected override IPlaneBinding Binding { get; } = new HttpBinding(host);

    protected override bool KeepsStudiosRunId => false;

    protected override bool ReadsAudit => false;

    [Fact]
    public async Task What_the_binding_cannot_do_is_unsupported()
    {
        var ct = TestContext.Current.CancellationToken;
        var ana = Contract.Member(Contract.NewWorkspace(), Kernel.WorkspaceRole.Admin);
        var sandbox = new Plans.SandboxPlan("default", "h") { Isolation = "SharedKernel" };
        foreach (var call in new Func<Task>[]
                 {
                     async () => await Binding.Agents.ProbeSandboxAsync(ana, sandbox, ct),
                     async () => await Binding.Agents.RunInSandboxAsync(ana, sandbox, new SandboxRunRequest("python", "print(1)"), ct),
                     async () => await Binding.Agents.VerifyAuditAsync(ana, new AuditRange(), ct),
                     async () => await Binding.Agents.ExportAuditAsync(ana, new AuditRange(), Stream.Null, ct),
                     async () => await Binding.Agents.ListMcpToolsAsync(ana, new AgentMcpServer("files", new Uri("https://mcp.example/")), ct),
                 })
        {
            (await call.Should().ThrowAsync<PlaneException>()).Which.Error.Code.Should().Be(StudioErrors.PlaneUnsupported);
        }

        (await Binding.Models.EstimateCostAsync(ana, "scripted/echo", 10, 10, ct)).Should().BeNull("the gateway does not expose a price over HTTP");
    }
}

[Trait("Category", "Contract")]
public sealed class HttpRunPlaneContract(InProcessBinding host) : RunPlaneContract
{
    protected override IPlaneBinding Binding { get; } = new HttpBinding(host);
}
