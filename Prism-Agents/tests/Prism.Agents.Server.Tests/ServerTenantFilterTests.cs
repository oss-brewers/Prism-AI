using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using static Prism.Agents.Server.Tests.ServerEndpointsTests;
using static Prism.Agents.Server.Tests.ServerRig;

namespace Prism.Agents.Server.Tests;

/// <summary>WP-8.4, <c>ServerTenantFilterTests</c> (design 11, section 9; design 09, section 1; TEN-3): every route refuses a request with no tenant,
/// and no route returns another tenant's run, approval or file, whatever the caller's permissions. Prism AI Workflow's routes are in
/// <see cref="WorkflowApiFilterTests"/>.</summary>
[Trait("Category", "Component")]
public sealed class ServerTenantFilterTests
{
    [Fact]
    public async Task A_request_with_no_tenant_is_refused_on_every_route()
    {
        await using var rig = await StartAsync();
        var routes = Routes(rig);
        using var noTenant = rig.ClientWithoutTenant([.. All, "runs.read_all_tenants@$system"]);
        using var anonymous = rig.Client(user: null, tenant: new Tenancy.TenantId("acme"));

        routes.Should().HaveCountGreaterThan(30, "every route of the package is checked");
        foreach (var (method, path) in routes)
        {
            using var refused = await noTenant.SendAsync(Request(method, path), Ct);
            using var unauthenticated = await anonymous.SendAsync(Request(method, path), Ct);

            await ShouldBeProblemAsync(refused, HttpStatusCode.Forbidden, AgentErrorCodes.TenantUnresolved);
            await ShouldBeProblemAsync(unauthenticated, HttpStatusCode.Unauthorized, AgentErrorCodes.TenantUnresolved);
        }
    }

    [Fact]
    public async Task No_route_returns_another_tenants_run_approval_or_file()
    {
        await using var rig = await StartAsync();
        var theirs = await rig.CreateRunAsync(Globex);
        var file = await rig.Services.GetRequiredService<IFileStore>().WriteAsync(Globex,
            new NewFile { Name = "secret.txt", MediaType = "text/plain", Run = theirs.Id, CreatedAt = rig.Time.GetUtcNow() }, new MemoryStream(Encoding.UTF8.GetBytes("globex only")), Ct);
        using var acme = rig.Client(permissions: All);
        var run = $"{Prefix}/runs/{theirs.Id}";

        using var record = await acme.GetAsync(run, Ct);
        using var result = await acme.GetAsync($"{run}/result", Ct);
        using var events = await acme.GetAsync($"{run}/events", Ct);
        using var content = await acme.GetAsync($"{run}/files/{file.Id}", Ct);
        using var approval = await acme.GetAsync($"{run}/approvals/{theirs.Id}%2F0%2Fc1", Ct);
        using var decide = await acme.PostAsJsonAsync($"{run}/approvals/{theirs.Id}%2F0%2Fc1", new { decision = "approve" }, Ct);
        using var answer = await acme.PostAsJsonAsync($"{run}/inputs/{theirs.Id}%2F0%2Fq1", new { answer = "x" }, Ct);
        using var cancel = await acme.PostAsync($"{run}/cancel", null, Ct);
        using var delete = await acme.DeleteAsync(run, Ct);
        var list = await acme.GetFromJsonAsync<System.Text.Json.JsonElement>($"{Prefix}/runs", Ct);

        foreach (var response in new[] { record, result, events, content, approval, decide, answer, cancel, delete })
        {
            var problem = await ShouldBeProblemAsync(response, HttpStatusCode.NotFound, AgentErrorCodes.RunNotFound);
            problem.GetRawText().Should().NotContain("globex").And.NotContain("secret.txt");
        }

        list.GetProperty("items").EnumerateArray().Should().BeEmpty("a list holds the caller's tenant's runs only");
        (await rig.Services.GetRequiredService<IRunStore>().GetAsync(Globex, theirs.Id, Ct))!.Status.Should().NotBe(RunStatus.Cancelled);
    }

    [Fact]
    public async Task A_tenant_header_is_not_a_tenant_the_resolver_reads_from_the_credential()
    {
        await using var rig = await StartAsync();
        var theirs = await rig.CreateRunAsync(Globex);
        using var acme = rig.Client(permissions: All);
        acme.DefaultRequestHeaders.Add("X-Tenant-Id", Globex.Value);

        using var record = await acme.GetAsync($"{Prefix}/runs/{theirs.Id}", Ct);

        await ShouldBeProblemAsync(record, HttpStatusCode.NotFound, AgentErrorCodes.RunNotFound);
    }

    // Each route of the package, with its parameters filled in.
    private static List<(string Method, string Path)> Routes(ServerRig rig) =>
    [
        .. rig.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith(Prefix, StringComparison.Ordinal))
            .SelectMany(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Select(m => (m, Fill(e.RoutePattern.RawText!)))),
    ];

    private static string Fill(string pattern) => pattern
        .Replace("{agent}", "support").Replace("{runId}", RunId.New(TimeProvider.System).Value).Replace("{fileId}", FileId.New(TimeProvider.System).Value)
        .Replace("{requestId}", "r1").Replace("{sessionId}", SessionId.New(TimeProvider.System).Value).Replace("{userId}", "user:bea")
        .Replace("{tenant}", "acme").Replace("{operationId}", OperationId.New(TimeProvider.System).Value);

    private static HttpRequestMessage Request(string method, string path) => new(new HttpMethod(method), path)
    {
        Content = method is "POST" or "PUT" ? new StringContent("{}", Encoding.UTF8, "application/json") : null,
    };
}
