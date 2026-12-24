using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Definition;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;

namespace Prism.Agents.Server.Tests;

/// <summary>A host application with <c>MapPrismAgents("/agents-api")</c> on ASP.NET Core's test server: the engine on the in-process host and Prism
/// Gateway's scripted model, the agent <c>support</c> with <c>find_order</c>, <c>refund_order</c> (which needs the approval of <c>user:lead</c>)
/// and <c>ask_user</c>, the tenants <c>acme</c> and <c>globex</c>, a test authentication scheme whose headers stand for a bearer token's
/// claims, the resolver of the claim <c>tenant</c>, and an authorizer that grants what the caller's <c>permission</c> claims name.</summary>
internal sealed class ServerRig : IAsyncDisposable
{
    public const string Prefix = "/agents-api";
    public static readonly TenantId Acme = new("acme");
    public static readonly TenantId Globex = new("globex");

    private readonly GatewayTestHost _models;

    private ServerRig(WebApplication app, GatewayTestHost models)
    {
        App = app;
        _models = models;
    }

    public WebApplication App { get; }

    public IServiceProvider Services => App.Services;

    public FakeTimeProvider Time => _models.Time;

    public FakeTool Refund { get; private set; } = null!;

    public FakeTool Find { get; private set; } = null!;

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<ServerRig> StartAsync(ScriptedResponse[]? script = null, Action<PrismAgentsServerOptions>? server = null, Action<IServiceCollection>? services = null,
        Action<WebApplication>? map = null, bool requireAuthorization = false, string environment = "Test")
    {
        var models = await GatewayTestHost.Create().WithTenant(Acme.Value).WithModel("helper", script ?? [ScriptedSteps.Answer("Your order shipped on Monday.")]).BuildAsync();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        var rig = (Refund: new FakeTool("refund_order", "Refunds an order.").Returns("Refunded."), Find: new FakeTool("find_order", "Finds an order.").Returns("Order 42: shipped."));
        var agents = builder.Services.AddPrismAgents(o => o.Tenancy.SingleTenant(Acme.Value)).UseTimeProvider(models.Time);
        agents.AddAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/helper")
            .AddTool(rig.Find, ToolRisk.ReadOnly).AddTool(rig.Refund, ToolRisk.StateChanging).AddTool(RuntimeTools.AskUser())
            .RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead")));
        builder.Services.AddSingleton<Microsoft.Extensions.AI.AIFunction>(rig.Find);
        builder.Services.AddSingleton<Microsoft.Extensions.AI.AIFunction>(rig.Refund);
        builder.Services.AddSingleton(models.Gateway);
        builder.Services.AddSingleton(models.Catalogue);
        builder.Services.Replace(ServiceDescriptor.Singleton(TenantResolvers.FromClaim("tenant")));
        builder.Services.AddSingleton<IPermissionAuthorizer>(new ClaimsAuthorizer());
        builder.Services.AddAuthentication(TestAuthentication.SchemeName).AddScheme<AuthenticationSchemeOptions, TestAuthentication>(TestAuthentication.SchemeName, null);
        builder.Services.AddAuthorization();
        builder.Services.AddPrismAgentsServer();
        services?.Invoke(builder.Services);

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        var group = app.MapPrismAgents(Prefix, server);
        if (requireAuthorization)
        {
            group.RequireAuthorization();
        }

        map?.Invoke(app);
        await app.StartAsync(Ct);
        await app.Services.GetRequiredService<ITenantStore>().CreateAsync(Globex, new NewTenant { CreatedAt = models.Time.GetUtcNow() }, Ct);
        var started = new ServerRig(app, models);
        started.Refund = rig.Refund;
        started.Find = rig.Find;
        return started;
    }

    /// <summary>A client whose requests carry the caller's claims: its name, its tenant, and the permissions it holds in that tenant (a permission
    /// <c>p@tenant</c> is held in the tenant named, <c>p@$system</c> in the system scope).</summary>
    public HttpClient Client(string? user = "user:ana", TenantId? tenant = null, params string[] permissions)
    {
        var client = App.GetTestClient();
        if (user is not null)
        {
            client.DefaultRequestHeaders.Add(TestAuthentication.UserHeader, user);
        }

        if ((tenant ?? Acme) is { } t && t.Value.Length > 0)
        {
            client.DefaultRequestHeaders.Add(TestAuthentication.TenantHeader, t.Value);
        }

        if (permissions.Length > 0)
        {
            client.DefaultRequestHeaders.Add(TestAuthentication.PermissionsHeader, string.Join(',', permissions));
        }

        return client;
    }

    /// <summary>A client of an authenticated caller whose credential names no tenant.</summary>
    public HttpClient ClientWithoutTenant(params string[] permissions)
    {
        var client = App.GetTestClient();
        client.DefaultRequestHeaders.Add(TestAuthentication.UserHeader, "user:ana");
        client.DefaultRequestHeaders.Add(TestAuthentication.PermissionsHeader, string.Join(',', permissions));
        return client;
    }

    /// <summary>Every permission of the routes, in the caller's tenant.</summary>
    public static string[] All => [Permissions.RunsStart, Permissions.RunsRead, Permissions.RunsReadContent, Permissions.RunsCancel, Permissions.RunsSuspend,
        Permissions.RunsAnswer, Permissions.ApprovalsDecide, Permissions.SettingsRead, Permissions.SettingsWrite, Permissions.PolicyWrite, Permissions.DataDelete,
        Permissions.TenantsManage, Permissions.TenantsExport];

    /// <summary>Starts a run of <c>support</c> as <c>user:ana</c> of acme, over HTTP, and returns its identifier.</summary>
    public async Task<RunId> StartRunAsync(string input = "Where is my order 42?", HttpClient? client = null)
    {
        using var response = await (client ?? Client(permissions: All)).PostAsJsonAsync($"{Prefix}/agents/support/runs", new { input }, Ct);
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return RunId.Parse(body.GetProperty("run").GetString()!);
    }

    /// <summary>Creates a run record of a tenant directly, with no model, for a tenant the scripted model does not serve.</summary>
    public async Task<RunRecord> CreateRunAsync(TenantId tenant)
    {
        var id = RunId.New(TimeProvider.System);
        var admission = await Services.GetRequiredService<IRunStore>().CreateAsync(tenant, new NewRun
        {
            Id = id,
            Session = SessionId.New(TimeProvider.System),
            SessionDefaults = new NewSession { EntryAgent = "support", CreatedAt = Time.GetUtcNow() },
            AgentName = "support",
            AgentVersion = "1",
            ConfigHash = "hash",
            Limits = RunLimits.Default,
            CreatedAt = Time.GetUtcNow(),
        }, Ct);
        return admission.Run!;
    }

    /// <summary>Waits until the run host reports the run in the status, polling the host.</summary>
    public async Task<RunHostState> WaitForAsync(RunId run, RunStatus status, TenantId? tenant = null)
    {
        var host = Services.GetRequiredService<IRunHost>();
        var deadline = TimeProvider.System.GetUtcNow() + TimeSpan.FromSeconds(30);
        while (true)
        {
            var state = await host.GetStateAsync(tenant ?? Acme, run, Ct);
            if (state is not null && state.Status == status && (status != RunStatus.WaitingForApproval && status != RunStatus.WaitingForInput || state.Pending.Count > 0))
            {
                return state;
            }

            if (state is { Status: RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled } || TimeProvider.System.GetUtcNow() > deadline)
            {
                var record = await Services.GetRequiredService<IRunStore>().GetAsync(tenant ?? Acme, run, Ct);
                throw new TimeoutException($"The run {run} did not reach {status}; it is {state?.Status} ({record?.Error?.Code}: {record?.Error?.Message}).");
            }

            await Task.Delay(10, Ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await App.StopAsync(CancellationToken.None);
        await App.DisposeAsync();
        await _models.DisposeAsync();
    }
}

/// <summary>The test scheme: <c>X-Test-User</c> names the caller, <c>X-Test-Tenant</c> its tenant claim, <c>X-Test-Permissions</c> its permission
/// claims and <c>X-Test-Roles</c> its roles. A request without <c>X-Test-User</c> is not authenticated.</summary>
internal sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";
    public const string UserHeader = "X-Test-User";
    public const string TenantHeader = "X-Test-Tenant";
    public const string PermissionsHeader = "X-Test-Permissions";
    public const string RolesHeader = "X-Test-Roles";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Headers[UserHeader].FirstOrDefault() is not { Length: > 0 } user)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim> { new("sub", user), new(ClaimTypes.Name, user) };
        if (Request.Headers[TenantHeader].FirstOrDefault() is { Length: > 0 } tenant)
        {
            claims.Add(new Claim("tenant", tenant));
        }

        claims.AddRange(Split(PermissionsHeader).Select(p => new Claim("permission", p)));
        claims.AddRange(Split(RolesHeader).Select(r => new Claim(ClaimTypes.Role, r)));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)), SchemeName)));
    }

    private IEnumerable<string> Split(string header) =>
        (Request.Headers[header].FirstOrDefault() ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>Grants a permission held by the caller's claims: <c>p</c> in the caller's own tenant, <c>p@tenant</c> in the tenant named.</summary>
internal sealed class ClaimsAuthorizer : IPermissionAuthorizer
{
    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct)
    {
        var own = caller.FindFirst("tenant")?.Value;
        var granted = caller.FindAll("permission").Any(c => c.Value == $"{permission}@{tenant.Value}" || (c.Value == permission && own == tenant.Value));
        return ValueTask.FromResult(granted);
    }
}
