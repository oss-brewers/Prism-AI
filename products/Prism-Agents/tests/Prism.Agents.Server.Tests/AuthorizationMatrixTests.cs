using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using static Prism.Agents.Server.Tests.ServerRig;

namespace Prism.Agents.Server.Tests;

/// <summary>WP-8.4, <c>AuthorizationMatrixTests</c> (adds to WP-3.6; design 09, section 6; design 11, section 9; exit criterion 4 of phase 8): the
/// routes of the server package are a committed table of the authorisation matrix (<c>records/wp-3.6-authorization-matrix.md</c>, "The routes of
/// the server package"). Every route the package maps has a row and every row a route; each route is not refused with its permission alone, and is
/// refused without it with 403, <c>auth.forbidden</c> and an <c>authorization.refused</c> record on the resource of its row.</summary>
[Trait("Category", "Component")]
public sealed partial class AuthorizationMatrixTests
{
    private const string SystemGrant = "runs.read_all_tenants@$system";

    public static TheoryData<string> Routes()
    {
        var data = new TheoryData<string>();
        foreach (var row in Matrix())
        {
            data.Add(row.Route);
        }

        return data;
    }

    [Fact]
    public async Task Every_route_the_package_maps_has_a_row_and_every_row_a_route()
    {
        await using var rig = await StartAsync();
        var mapped = rig.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.StartsWith(Prefix, StringComparison.Ordinal))
            .SelectMany(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Select(m => $"{m} {e.RoutePattern.RawText![Prefix.Length..]}"))
            .ToList();
        var rows = Matrix().Select(r => r.Route).ToList();

        rows.Should().OnlyHaveUniqueItems();
        mapped.Except(rows).Should().BeEmpty("every route of the server package has a row of the committed matrix");
        rows.Except(mapped).Should().BeEmpty("every row names a route the package maps");
        Matrix().Select(r => r.Permission).Should().OnlyContain(p => typeof(Permissions).GetFields().Any(f => (string?)f.GetRawConstantValue() == p));
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task A_route_is_not_refused_with_its_permission_alone(string route)
    {
        var row = Matrix().Single(r => r.Route == route);
        await using var rig = await StartAsync([ScriptedSteps.Answer("First."), ScriptedSteps.Answer("Second.")]);
        var target = await TargetAsync(rig);
        using var client = rig.Client("user:bea", permissions: row.Scope == "system" ? SystemGrant : row.Permission);

        using var response = await client.SendAsync(Request(row, target), HttpCompletionOption.ResponseHeadersRead, Ct);

        response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden, $"{route} is allowed with {row.Permission} alone: {await Body(response)}");
        response.StatusCode.Should().NotBe(HttpStatusCode.InternalServerError, await Body(response));
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task A_route_is_refused_without_its_permission_and_the_refusal_is_audited(string route)
    {
        var row = Matrix().Single(r => r.Route == route);
        await using var rig = await StartAsync([ScriptedSteps.Answer("First."), ScriptedSteps.Answer("Second.")]);
        var target = await TargetAsync(rig);
        var others = All.Append(SystemGrant).Append(Permissions.SessionsContinueAny).Where(p => p != row.Permission && !(row.Scope == "system" && p == SystemGrant)).ToArray();
        using var client = rig.Client("user:bea", permissions: others);

        using var response = await client.SendAsync(Request(row, target), Ct);

        var problem = await ServerEndpointsTests.ShouldBeProblemAsync(response, HttpStatusCode.Forbidden, AgentErrorCodes.AuthForbidden);
        problem.GetProperty("detail").GetString().Should().Contain(row.Permission).And.NotContain(target.Run.Value);
        var chain = row.Scope == "system" ? TenantId.System : Acme;
        var records = await rig.Services.GetRequiredService<IAuditStore>().ReadAsync(chain, AuditRange.All, Ct).ToListAsync(Ct);
        records.Should().Contain(r => r.Action == AuditActions.AuthorizationRefused && r.Details["permission"] == row.Permission
            && (r.TargetKind == (row.Resource ?? "tenant") || r.TargetKind == "tenant"),
            $"{route} asks for {row.Permission} on {row.Resource ?? "the tenant"}, or first in the tenant it names (WP-9.4)");
    }

    private static async Task<Target> TargetAsync(ServerRig rig)
    {
        var run = await rig.StartRunAsync(client: rig.Client("user:ana", permissions: All));
        await rig.WaitForAsync(run, RunStatus.Completed);
        var record = (await rig.Services.GetRequiredService<IRunStore>().GetAsync(Acme, run, Ct))!;
        return new Target(run, record.Session);
    }

    private static HttpRequestMessage Request(MatrixRow row, Target target)
    {
        var (method, pattern) = (row.Route[..row.Route.IndexOf(' ')], row.Route[(row.Route.IndexOf(' ') + 1)..]);
        var path = pattern.Replace("{agent}", "support").Replace("{runId}", target.Run.Value).Replace("{fileId}", FileId.New(TimeProvider.System).Value)
            .Replace("{requestId}", "r1").Replace("{sessionId}", target.Session.Value).Replace("{userId}", "user:carl").Replace("{tenant}", Acme.Value)
            .Replace("{operationId}", OperationId.New(TimeProvider.System).Value);
        var body = row.Route switch
        {
            "POST /agents/{agent}/runs" => """{"input":"Hi."}""",
            "PUT /runs/{runId}/approvals/{requestId}" => """{"number":"42"}""",
            "POST /runs/{runId}/approvals/{requestId}" => """{"decision":"approve"}""",
            "POST /runs/{runId}/inputs/{requestId}" => """{"answer":"x"}""",
            "PUT /tenant/settings" => """{"version":1,"settings":{}}""",
            "PUT /tenant/approval-policy" => """{"rules":[]}""",
            "PUT /tenant/quotas" => """{"items":[]}""",
            "POST /admin/tenants/{tenant}/suspend" => """{"reason":"Unpaid."}""",
            _ => null,
        };
        return new HttpRequestMessage(new HttpMethod(method), Prefix + path) { Content = body is null ? null : new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private static async Task<string> Body(HttpResponseMessage response) =>
        response.Content.Headers.ContentType?.MediaType == "text/event-stream" ? "(a stream)" : await response.Content.ReadAsStringAsync(Ct);

    private static List<MatrixRow> Matrix()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "design", "Prism-Agents", "implementation", "records", "wp-3.6-authorization-matrix.md")).ReplaceLineEndings("\n");
        return [.. Row().Matches(text).Select(m => new MatrixRow(m.Groups["route"].Value, m.Groups["perm"].Value, m.Groups["scope"].Value,
            m.Groups["res"].Value == "—" ? null : m.Groups["res"].Value))];
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "design", "Prism-Agents")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("The repository's design folder was not found above the test's directory.");
    }

    [GeneratedRegex(@"^\| `(?<route>(GET|POST|PUT|DELETE) /[^`]*)` \| `(?<perm>[a-z_]+\.[a-z_]+)` \| (?<scope>tenant|system) \| (?<res>\w+|—) \|$", RegexOptions.Multiline)]
    private static partial Regex Row();

    private sealed record MatrixRow(string Route, string Permission, string Scope, string? Resource);

    private sealed record Target(RunId Run, SessionId Session);
}
