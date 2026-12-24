using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Prism.Agents.Audit;
using Prism.Agents.Definition;
using Prism.Agents.PrismWorkflow;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using static Prism.Agents.Server.Tests.ServerEndpointsTests;
using AgentsAuditStore = Prism.Agents.Storage.IAuditStore;

namespace Prism.Agents.Server.Tests;

/// <summary>WP-8.4, <c>ServerTenantFilterTests</c> for Prism AI Workflow's own routes (design 11, section 9; design 08, section 3.10; ADR-025): the
/// routes <c>MapPrismAgentsWorkflowApi</c> maps pass the same filter: no tenant is refused; an instance or an approval of another tenant is not found;
/// a tenant header or claim the caller brings is replaced by the tenant from the credential; each allowed route needs the permission of the library's
/// matching operation; and a route outside the allow-list is not found.</summary>
[Trait("Category", "Component")]
public sealed class WorkflowApiFilterTests
{
    private const string Prefix = "/workflow-api";
    private static readonly TenantId Acme = new("acme");
    private static readonly TenantId Globex = new("globex");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_instance_of_the_callers_tenant_is_read_and_one_of_another_tenant_is_not_found()
    {
        await using var rig = await Rig.StartAsync();
        var mine = await rig.InstanceAsync(Acme);
        var theirs = await rig.InstanceAsync(Globex);
        using var acme = rig.Client(Acme, Permissions.RunsRead, Permissions.RunsCancel);

        using var read = await acme.GetAsync($"{Prefix}/instances/{mine.InstanceId}", Ct);
        using var logs = await acme.GetAsync($"{Prefix}/instances/{mine.InstanceId}/logs", Ct);
        using var foreign = await acme.GetAsync($"{Prefix}/instances/{theirs.InstanceId}", Ct);
        using var foreignLogs = await acme.GetAsync($"{Prefix}/instances/{theirs.InstanceId}/logs", Ct);
        using var foreignCancel = await acme.PostAsJsonAsync($"{Prefix}/instances/{theirs.InstanceId}/cancel", new { reason = "x" }, Ct);

        read.StatusCode.Should().Be(HttpStatusCode.OK, await read.Content.ReadAsStringAsync(Ct));
        (await read.Content.ReadAsStringAsync(Ct)).Should().Contain(mine.InstanceId);
        logs.StatusCode.Should().Be(HttpStatusCode.OK);
        (foreign.StatusCode, foreignLogs.StatusCode, foreignCancel.StatusCode).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound));
        (await rig.Instances.GetAsync(theirs.InstanceId, Ct))!.Status.Should().Be(InstanceStatus.Pending, "another tenant's instance is untouched");
    }

    [Fact]
    public async Task A_tenant_the_caller_names_in_a_header_is_ignored_and_the_credentials_tenant_is_used()
    {
        await using var rig = await Rig.StartAsync();
        var theirs = await rig.InstanceAsync(Globex);
        using var acme = rig.Client(Acme, Permissions.RunsRead);
        acme.DefaultRequestHeaders.Add("X-Tenant-Id", Globex.Value);

        using var foreign = await acme.GetAsync($"{Prefix}/instances/{theirs.InstanceId}", Ct);
        using var approvals = await rig.Client(Acme, Permissions.ApprovalsDecide).GetAsync($"{Prefix}/approvals", Ct);

        foreign.StatusCode.Should().Be(HttpStatusCode.NotFound);
        approvals.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_approval_queue_lists_the_callers_tenants_and_a_decision_on_another_tenants_approval_is_not_found()
    {
        await using var rig = await Rig.StartAsync();
        var mine = await rig.ApprovalAsync(Acme);
        var theirs = await rig.ApprovalAsync(Globex);
        using var acme = rig.Client(Acme, Permissions.ApprovalsDecide);

        var list = await acme.GetFromJsonAsync<System.Text.Json.JsonElement>($"{Prefix}/approvals", Ct);
        using var decided = await acme.PostAsJsonAsync($"{Prefix}/approvals/{theirs.ApprovalId}/decision", new { decision = "approve" }, Ct);

        var ids = list.GetProperty("items").EnumerateArray().Select(a => a.GetProperty("approvalId").GetString()).ToList();
        ids.Should().Contain(mine.ApprovalId).And.NotContain(theirs.ApprovalId);
        decided.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await rig.Approvals.GetAsync(theirs.ApprovalId, Ct))!.State.Should().Be(ApprovalState.Pending);
    }

    [Fact]
    public async Task Each_allowed_route_needs_the_permission_of_the_librarys_operation_and_a_refusal_is_audited()
    {
        await using var rig = await Rig.StartAsync();
        var mine = await rig.InstanceAsync(Acme);
        var approval = await rig.ApprovalAsync(Acme);
        using var nobody = rig.Client(Acme, Permissions.RunsStart);

        var refused = new List<HttpResponseMessage>
        {
            await nobody.GetAsync($"{Prefix}/instances/{mine.InstanceId}", Ct),
            await nobody.PostAsJsonAsync($"{Prefix}/instances/{mine.InstanceId}/suspend", new { reason = "x" }, Ct),
            await nobody.GetAsync($"{Prefix}/approvals", Ct),
            await nobody.PostAsJsonAsync($"{Prefix}/approvals/{approval.ApprovalId}/decision", new { decision = "approve" }, Ct),
            await nobody.GetAsync($"{Prefix}/workflows/agent:support/versions/1/nodes", Ct),
            await nobody.PutAsJsonAsync($"{Prefix}/workflows/agent:support/versions/1/nodes/tool:refund_order", new { mode = "RequireApproval" }, Ct),
        };

        foreach (var response in refused)
        {
            await ShouldBeProblemAsync(response, HttpStatusCode.Forbidden, AgentErrorCodes.AuthForbidden);
            response.Dispose();
        }

        var audit = await rig.App.Services.GetRequiredService<AgentsAuditStore>().ReadAsync(Acme, AuditRange.All, Ct).ToListAsync(Ct);
        audit.Where(r => r.Action == AuditActions.AuthorizationRefused).Select(r => r.Details["permission"]).Should()
            .BeEquivalentTo([Permissions.RunsRead, Permissions.RunsSuspend, Permissions.ApprovalsDecide, Permissions.ApprovalsDecide, Permissions.SettingsRead, Permissions.PolicyWrite]);
        audit.Should().Contain(r => r.Action == AuditActions.AuthorizationRefused && r.TargetKind == "run" && r.TargetId == mine.CorrelationId,
            "an instance of an agent's run is authorised as that run");
    }

    [Fact]
    public async Task A_route_outside_the_allow_list_is_not_found()
    {
        await using var rig = await Rig.StartAsync();
        var mine = await rig.InstanceAsync(Acme);
        using var all = rig.Client(Acme, ServerRig.All);

        var outside = new List<HttpResponseMessage>
        {
            await all.GetAsync($"{Prefix}/workflows", Ct),
            await all.GetAsync($"{Prefix}/instances", Ct),
            await all.PostAsJsonAsync($"{Prefix}/instances/{mine.InstanceId}/rerun", new { mode = "restart" }, Ct),
            await all.PostAsJsonAsync($"{Prefix}/instances/{mine.InstanceId}/retry", new { reason = "x" }, Ct),
            await all.GetAsync($"{Prefix}/instances/{mine.InstanceId}/requests", Ct),
            await all.PostAsJsonAsync($"{Prefix}/instances/{mine.InstanceId}/requests/r1/response", new { response = "x" }, Ct),
            await all.PostAsJsonAsync($"{Prefix}/workflows/agent:support/instances", new { context = new { } }, Ct),
            await all.PutAsJsonAsync($"{Prefix}/workflows/agent:support/versions/1/nodes", new { nodes = new { } }, Ct),
            await all.PutAsJsonAsync($"{Prefix}/workflows/agent:support/versions/1/nodes/approve-step", new { mode = "Autonomous" }, Ct),
            await all.GetAsync($"{Prefix}/instances/{mine.InstanceId}/events", Ct),
            await all.GetAsync($"{Prefix}/diagnostics/metrics", Ct),
        };

        foreach (var response in outside)
        {
            response.StatusCode.Should().Be(HttpStatusCode.NotFound, response.RequestMessage!.RequestUri!.ToString());
            response.Dispose();
        }
    }

    [Fact]
    public async Task A_request_with_no_tenant_is_refused_on_every_allowed_route()
    {
        await using var rig = await Rig.StartAsync();
        var mine = await rig.InstanceAsync(Acme);
        using var noTenant = rig.Client(null, ServerRig.All);

        using var read = await noTenant.GetAsync($"{Prefix}/instances/{mine.InstanceId}", Ct);
        using var approvals = await noTenant.GetAsync($"{Prefix}/approvals", Ct);

        await ShouldBeProblemAsync(read, HttpStatusCode.Forbidden, AgentErrorCodes.TenantUnresolved);
        await ShouldBeProblemAsync(approvals, HttpStatusCode.Forbidden, AgentErrorCodes.TenantUnresolved);
    }

    [Fact]
    public async Task An_allowed_control_and_a_tools_policy_reach_Prism_AI_Workflow_for_the_callers_tenant()
    {
        await using var rig = await Rig.StartAsync();
        var mine = await rig.InstanceAsync(Acme);
        using var acme = rig.Client(Acme, Permissions.RunsCancel, Permissions.PolicyWrite);

        using var cancelled = await acme.PostAsJsonAsync($"{Prefix}/instances/{mine.InstanceId}/cancel", new { reason = "Withdrawn." }, Ct);
        var version = (await rig.App.Services.GetRequiredService<IAgentCatalog>().FindAsync("support", null, Acme, Ct))!.Version;
        var nodes = $"{Prefix}/workflows/agent.support/versions/{version}/nodes";
        using var policy = await acme.PutAsJsonAsync($"{nodes}/tool:refund_order", new { mode = "RequireApproval" }, Ct);
        using var listed = await rig.Client(Acme, Permissions.SettingsRead).GetAsync(nodes, Ct);

        ((int)cancelled.StatusCode).Should().BeLessThan(500).And.NotBe(403).And.NotBe(404, await cancelled.Content.ReadAsStringAsync(Ct));
        policy.IsSuccessStatusCode.Should().BeTrue(await policy.Content.ReadAsStringAsync(Ct));
        listed.IsSuccessStatusCode.Should().BeTrue(await listed.Content.ReadAsStringAsync(Ct));
        (await listed.Content.ReadAsStringAsync(Ct)).Should().Contain("tool:refund_order");
    }

    private sealed class Rig : IAsyncDisposable
    {
        private readonly GatewayTestHost _models;

        private Rig(WebApplication app, GatewayTestHost models)
        {
            App = app;
            _models = models;
        }

        public WebApplication App { get; }

        public IInstanceStore Instances => App.Services.GetRequiredService<IInstanceStore>();

        public IApprovalStore Approvals => App.Services.GetRequiredService<IApprovalStore>();

        public static async Task<Rig> StartAsync()
        {
            var models = await GatewayTestHost.Create().WithTenant(Acme.Value).StartingAt(DateTimeOffset.UtcNow).WithModel("helper", ScriptedSteps.Answer("Done.")).BuildAsync();
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            var refund = new FakeTool("refund_order", "Refunds an order.").Returns("Refunded.");
            builder.Services.AddSingleton<Microsoft.Extensions.AI.AIFunction>(refund);
            builder.Services.AddPrismAgents(o => o.Tenancy.SingleTenant(Acme.Value))
                .AddAgent("support", a => a.WithInstructions("You help.").UseModel("scripted/helper").AddTool(refund, Tools.ToolRisk.StateChanging))
                .UsePrismWorkflowHost(host => host.RunBackgroundServices(RunHostRole.Starter));
            builder.Services.Configure<PrismWorkflowRunHostOptions>(o => o.HostInstance = "server-tests");
            builder.Services.AddSingleton(models.Gateway);
            builder.Services.AddSingleton(models.Catalogue);
            builder.Services.Replace(ServiceDescriptor.Singleton(TenantResolvers.FromClaim("tenant")));
            builder.Services.AddSingleton<IPermissionAuthorizer>(new ClaimsAuthorizer());
            builder.Services.AddAuthentication(TestAuthentication.SchemeName).AddScheme<AuthenticationSchemeOptions, TestAuthentication>(TestAuthentication.SchemeName, null);
            builder.Services.AddAuthorization();
            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapPrismAgentsWorkflowApi(Prefix);
            await app.StartAsync(Ct);
            return new Rig(app, models);
        }

        public HttpClient Client(TenantId? tenant, params string[] permissions)
        {
            var client = App.GetTestClient();
            client.DefaultRequestHeaders.Add(TestAuthentication.UserHeader, "user:ana");
            if (tenant is { } t)
            {
                client.DefaultRequestHeaders.Add(TestAuthentication.TenantHeader, t.Value);
            }

            client.DefaultRequestHeaders.Add(TestAuthentication.PermissionsHeader, string.Join(',', permissions));
            return client;
        }

        public async Task<WorkflowInstance> InstanceAsync(TenantId tenant)
        {
            using var scope = TenantScope.Begin(tenant.Value);
            var run = RunId.New(TimeProvider.System);
            return await Instances.CreateAsync(new CreateInstanceRequest
            {
                InstanceId = Guid.NewGuid().ToString("N"),
                TenantId = tenant.Value,
                WorkflowName = "agent:support",
                WorkflowVersion = "1",
                CorrelationId = run.Value,
                IdempotencyKey = run.Value,
            }, Ct);
        }

        public async Task<ApprovalRequest> ApprovalAsync(TenantId tenant)
        {
            var instance = await InstanceAsync(tenant);
            using var scope = TenantScope.Begin(tenant.Value);
            return await Approvals.CreateAsync(new ApprovalRequest
            {
                ApprovalId = Guid.NewGuid().ToString("N"),
                InstanceId = instance.InstanceId,
                TenantId = tenant.Value,
                ExecutorId = "tool:refund_order",
                Assignees = ["user:ana"],
                CreatedAt = DateTimeOffset.UtcNow,
                ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
            }, Ct);
        }

        public async ValueTask DisposeAsync()
        {
            await App.StopAsync(CancellationToken.None);
            await App.DisposeAsync();
            await _models.DisposeAsync();
        }
    }
}
