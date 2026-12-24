using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway.Hosting;
using Prism.Gateway.Testing;

namespace Prism.Agents.Protocols.A2A.Tests;

/// <summary>Two processes' worth of Prism-Agents in one: the remote side is an ASP.NET Core application on Kestrel on a free port of loopback,
/// serving the agent <c>researcher</c> (Prism Gateway's scripted model <c>helper</c>) over both bindings, with a bearer scheme whose tokens stand for
/// a caller, its tenant and its permissions, the resolver of the claim <c>tenant</c> and an authorizer that grants what the token holds; the
/// calling side is the client's services, with the outbound guard (loopback allowed by name, as an operator allows a host) and a secret
/// provider of the test's, which holds the token each tenant presents.</summary>
internal sealed class A2ARig : IAsyncDisposable
{
    public const string RpcPath = "/a2a/researcher/rpc";
    public const string RestPath = "/a2a/researcher/rest";
    public static readonly TenantId Acme = new("acme");
    public static readonly TenantId Globex = new("globex");

    private readonly GatewayTestHost _models;

    private A2ARig(WebApplication app, GatewayTestHost models, Uri address, ServiceProvider client, TestSecrets secrets)
    {
        App = app;
        _models = models;
        Address = address;
        Client = client;
        Secrets = secrets;
    }

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The remote application.</summary>
    public WebApplication App { get; }

    /// <summary>The remote application's base address, <c>http://127.0.0.1:port</c>.</summary>
    public Uri Address { get; }

    /// <summary>The calling side's services.</summary>
    public ServiceProvider Client { get; }

    public TestSecrets Secrets { get; }

    /// <summary>The remote side's clock.</summary>
    public Microsoft.Extensions.Time.Testing.FakeTimeProvider Time => _models.Time;

    /// <summary>The remote agent's scripted model.</summary>
    public ScriptedChatClient RemoteModel => _models.Provider.ChatClient("helper");

    public static async Task<A2ARig> StartAsync(ScriptedResponse[] remote, Action<A2AServingOptions>? serving = null)
    {
        var models = await GatewayTestHost.Create().WithTenant(Acme.Value).WithModel("helper", remote).BuildAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var book = new FakeTool("book_trip", "Books a trip.").Returns("Booked.");
        builder.Services.AddPrismAgents(o => o.Tenancy.SingleTenant(Acme.Value)).UseTimeProvider(models.Time)
            .AddAgent("researcher", a => a.WithInstructions("You answer questions about places.").UseModel("scripted/helper")
                .AddTool(book, ToolRisk.StateChanging).RequireApproval(r => r.ForTool("book_trip").AssignTo("user:lead")));
        builder.Services.AddSingleton<AIFunction>(book);
        builder.Services.AddSingleton(models.Gateway);
        builder.Services.AddSingleton(models.Catalogue);
        builder.Services.Replace(ServiceDescriptor.Singleton(TenantResolvers.FromClaim("tenant")));
        builder.Services.AddSingleton<IPermissionAuthorizer>(new TokenAuthorizer());
        builder.Services.AddAuthentication(BearerTokens.SchemeName).AddScheme<AuthenticationSchemeOptions, BearerTokens>(BearerTokens.SchemeName, null);
        builder.Services.AddAuthorization();

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapA2AJsonRpc("researcher", RpcPath, serving);
        app.MapA2AHttpJson("researcher", RestPath, serving);
        await app.StartAsync(Ct);
        await app.Services.GetRequiredService<ITenantStore>().CreateAsync(Globex, new NewTenant { CreatedAt = models.Time.GetUtcNow() }, Ct);
        var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/'));

        var secrets = new TestSecrets();
        secrets.Set(TenantId.Default.Value, "researcher-token", "Bearer acme-full");
        secrets.Set(null, "researcher-token", "Bearer acme-start-only");
        var services = new ServiceCollection();
        services.AddSingleton<ISecretProvider>(secrets);
        services.AddLogging();
        services.AddPrismAgents(o =>
        {
            o.Http.Outbound.RequireTls = false;
            o.Http.Outbound.AllowedHosts.Add("127.0.0.1");
        });
        return new A2ARig(app, models, address, services.BuildServiceProvider(), secrets);
    }

    /// <summary>The registration of the remote agent, named <c>researcher</c>, whose requests carry the <c>Authorization</c> header from the secret
    /// <c>researcher-token</c>.</summary>
    public A2AAgentRegistration Registration(A2ABinding binding = A2ABinding.JsonRpc, A2ACredentialScope scope = A2ACredentialScope.Tenant) => new()
    {
        Name = "researcher",
        Url = new Uri(Address, binding == A2ABinding.JsonRpc ? RpcPath : RestPath),
        Binding = binding,
        Headers = new Dictionary<string, string> { ["Authorization"] = "researcher-token" },
        CredentialScope = scope,
        Risk = ToolRisk.ReadOnly,
        Timeout = TimeSpan.FromSeconds(30),
    };

    public Task<A2AAgentToolProvider> ProviderAsync(A2AAgentRegistration? registration = null) =>
        A2AAgentToolProvider.CreateAsync(registration ?? Registration(), Client, TenantId.Default, Ct);

    /// <summary>A host whose agent <c>support</c> has the remote agent as a tool and answers from the scripted model <c>helper</c>.</summary>
    public static Task<AgentTestHost> CallerAsync(IToolProvider provider, params ScriptedResponse[] script) =>
        AgentTestHost.Create()
            .WithModel("helper", script)
            .WithAgent("support", a => a.WithInstructions("You help travellers.").UseModel("scripted/helper").AddTools(provider))
            .BuildAsync(Ct);

    /// <summary>Runs the calling agent to its end, and returns its result and its first step.</summary>
    public static async Task<(RunResult Result, StepRecord Step)> RunAsync(AgentTestHost host, string text = "What is the capital of France?")
    {
        var result = await host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, text)] }, Ct);
        var step = (await host.Services.GetRequiredService<IStepJournal>().ReadAsync(host.Tenant, result.Run, 0, Ct)).Step!;
        return (result, step);
    }

    /// <summary>The remote side's runs of a tenant, newest first.</summary>
    public async Task<IReadOnlyList<RunRecord>> RemoteRunsAsync(TenantId tenant) =>
        (await App.Services.GetRequiredService<IRunStore>().ListAsync(tenant, new RunQuery { Limit = 200 }, Ct)).Items;

    /// <summary>The remote side's audit records of a tenant.</summary>
    public async Task<IReadOnlyList<AuditRecord>> RemoteAuditAsync(TenantId tenant)
    {
        var records = new List<AuditRecord>();
        await foreach (var record in App.Services.GetRequiredService<IAuditStore>().ReadAsync(tenant, AuditRange.All, Ct))
        {
            records.Add(record);
        }

        return records;
    }

    public async ValueTask DisposeAsync()
    {
        await Client.DisposeAsync();
        await App.StopAsync(CancellationToken.None);
        await App.DisposeAsync();
        await _models.DisposeAsync();
    }
}

/// <summary>The remote side's scheme: <c>Authorization: Bearer &lt;token&gt;</c>, where each known token stands for a caller, its tenant and the
/// permissions it holds there. A request without a known token is not authenticated.</summary>
internal sealed class BearerTokens(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "TestBearer";

    private static readonly string[] Full = [Permissions.RunsStart, Permissions.RunsRead, Permissions.RunsReadContent, Permissions.RunsCancel];

    public static readonly IReadOnlyDictionary<string, (string User, string? Tenant, string[] Permissions)> Tokens = new Dictionary<string, (string, string?, string[])>
    {
        ["acme-full"] = ("user:caller", "acme", Full),
        ["acme-start-only"] = ("user:limited", "acme", [Permissions.RunsStart]),
        ["globex-full"] = ("user:other", "globex", Full),
        ["no-tenant"] = ("user:lost", null, Full),
    };

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal) || !Tokens.TryGetValue(header["Bearer ".Length..], out var token))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim> { new("sub", token.User), new(ClaimTypes.Name, token.User) };
        if (token.Tenant is not null)
        {
            claims.Add(new Claim("tenant", token.Tenant));
        }

        claims.AddRange(token.Permissions.Select(p => new Claim("permission", p)));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)), SchemeName)));
    }
}

/// <summary>Grants a permission the caller's token holds, in the caller's own tenant.</summary>
internal sealed class TokenAuthorizer : IPermissionAuthorizer
{
    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
        ValueTask.FromResult(caller.FindFirst("tenant")?.Value == tenant.Value && caller.FindAll("permission").Any(c => c.Value == permission));
}

/// <summary>A secret provider of the test's: values by tenant and name.</summary>
internal sealed class TestSecrets : ISecretProvider
{
    private readonly ConcurrentDictionary<(string? Tenant, string Name), string> _values = new();

    public ConcurrentQueue<(string? Tenant, string Name)> Reads { get; } = new();

    public void Set(string? tenant, string name, string value) => _values[(tenant, name)] = value;

    public ValueTask<SecretValue> GetAsync(SecretReference reference, string? tenant, CancellationToken ct)
    {
        Reads.Enqueue((tenant, reference.Name));
        return _values.TryGetValue((tenant, reference.Name), out var value)
            ? ValueTask.FromResult(new SecretValue(value, "1"))
            : throw new KeyNotFoundException($"No secret '{reference.Name}' for the tenant '{tenant}'.");
    }
}
