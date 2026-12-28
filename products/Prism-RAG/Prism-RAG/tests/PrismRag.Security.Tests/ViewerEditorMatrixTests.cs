using PrismRag.Abstractions.Access;
using System.Net;
using System.Text.RegularExpressions;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Security.Tests;

/// <summary>
/// The distinctions between the Viewer and Editor roles (FR-ID-012, product document 02, section 1.1; WP-9.1), generated
/// from the routes of the running API host: every route that declares a permission, of every kind of resource, is called
/// as a viewer and as an editor of the workspace, on a resource shared with the workspace and owned by its owner, and the
/// answer must be the one the role matrix predicts. A kind of resource no seeder makes fails the suite, and so does a
/// state-changing route a viewer may call that is not a reviewed use of what the workspace shares.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed partial class ViewerEditorMatrixTests(PostgresFixture server) : IAsyncLifetime
{
    /// <summary>
    /// The state-changing routes a viewer may call, each a use of what the workspace shares, which the role matrix grants
    /// every member, or a member's own things: reviewed one by one, with the reason.
    /// </summary>
    private static readonly Dictionary<string, string> _viewerUse = new(StringComparer.Ordinal)
    {
        ["POST /rag/v1/retrieval/"] = "Searching shared datasets is using them.",
        ["POST /rag/v1/retrieval/comparison"] = "Comparing retrieval settings on shared datasets reads them and changes nothing.",
        ["POST /rag/v1/answers/"] = "An answer from shared datasets is using them; nothing of it is stored.",
        ["POST /rag/v1/citations:attribute"] = "Attributing the caller's own text to passages it may read changes nothing.",
        ["POST /rag/v1/external/retrieval"] = "The external retrieval contract searches shared datasets.",
        ["POST /rag/v1/tools/graph-neighbours"] = "The retrieval tools read shared datasets and change nothing.",
        ["POST /rag/v1/tools/grep-chunks"] = "The retrieval tools read shared datasets and change nothing.",
        ["POST /rag/v1/tools/navigate-structure"] = "The retrieval tools read shared datasets and change nothing.",
        ["POST /rag/v1/tools/navigate-tree"] = "The retrieval tools read shared datasets and change nothing.",
        ["POST /rag/v1/tools/read-chunks"] = "The retrieval tools read shared datasets and change nothing.",
        ["POST /rag/v1/tools/search-keyword-chunks"] = "The retrieval tools read shared datasets and change nothing.",
        ["POST /rag/v1/tools/search-metadata"] = "The retrieval tools read shared datasets and change nothing.",
        ["POST /rag/v1/tools/search-semantic-chunks"] = "The retrieval tools read shared datasets and change nothing.",
        ["POST /rag/v1/templates:validate"] = "Validating a template document reads it and stores nothing.",
        ["POST /rag/v1/templates:test"] = "Testing a template runs it on a sample the caller sends and stores nothing.",
        ["POST /rag/v1/templates:export"] = "Exporting templates reads them and changes nothing.",
        ["POST /rag/v1/memories/{memoryId:guid}/items/search"] = "Searching a shared memory reads it.",
        ["DELETE /rag/v1/memories/users/{subject}"] = "A user may have themselves forgotten; anyone else needs a tenant administrator, which the memory service checks.",
        ["POST /mcp/"] = "The MCP transport posts every call; its tools only read: they list datasets and documents, retrieve passages and read chunks.",
    };

    // The least role each tenant-level permission needs (RoleMatrix in the Access module).
    private static readonly Dictionary<Permission, string> _workspaceLevel = new()
    {
        [Permission.Read] = "viewer",
        [Permission.Create] = "editor",
        [Permission.Edit] = "admin",
        [Permission.Delete] = "owner",
        [Permission.ManageIntegrations] = "admin",
        [Permission.ManageMembers] = "admin",
        [Permission.ViewUsage] = "admin",
        [Permission.ManageWorkspace] = "owner",
    };

    private static readonly string[] _ranks = ["viewer", "editor", "admin", "owner"];

    // The kinds of resource the suite seeds; a route of any other kind fails it.
    private static readonly HashSet<string> _seeded = new(StringComparer.Ordinal) { "dataset", "document", "memory" };

    private SecurityHost _host = null!;
    private Caller _owner = null!;
    private Caller _editor = null!;
    private Caller _viewer = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await SecurityHost.StartAsync(server);
        _owner = await _host.SignUpAsync("owner");
        _editor = await _host.SignUpAsync("editor");
        _viewer = await _host.SignUpAsync("viewer");
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public void Every_state_changing_route_a_viewer_may_call__is_a_reviewed_use_of_what_the_workspace_shares()
    {
        var routes = _host.Routes.Where(route => route.Security is PermissionEndpoint { Permission: Permission.Read })
            .SelectMany(route => route.Methods.Where(method => method is not ("GET" or "HEAD")).Select(method => $"{method} {route.Pattern}"))
            .ToList();

        routes.Where(route => !_viewerUse.ContainsKey(route)).Should().BeEmpty("a route that changes something and needs only Read lets a viewer change it");
        _viewerUse.Keys.Where(route => !routes.Contains(route)).Should().BeEmpty("a reviewed route that no longer exists, or needs more than Read, leaves the list");
    }

    [Fact]
    public void Every_kind_of_resource_with_a_route__has_a_seeder()
    {
        var kinds = _host.Routes.Select(route => route.Security).OfType<PermissionEndpoint>().Select(security => security.ResourceKind).Distinct().ToList();

        kinds.Where(kind => kind != ResourceRef.WorkspaceKind && !_seeded.Contains(kind)).Should().BeEmpty("each kind's routes must be called on a seeded resource");
    }

    [Fact]
    public async Task Viewer_and_editor__are_answered_as_the_role_matrix_predicts_on_every_permission_route()
    {
        var failures = new List<string>();
        var routes = _host.Routes.Where(route => route.Security is PermissionEndpoint).ToList();
        routes.Should().NotBeEmpty();
        foreach (var route in routes)
        {
            var security = (PermissionEndpoint)route.Security!;
            foreach (var method in route.Methods)
            {
                // A workspace and a resource of their own for every route, so that a call that is allowed and changes them changes nothing for the next.
                var team = await SecurityHost.TeamAsync(_owner, "Team", (_editor, "editor"), (_viewer, "viewer"));
                var path = await PathAsync(route.Pattern, security.ResourceKind, team);

                // The viewer first: a call it is refused changes nothing that the editor's call then needs.
                foreach (var principal in new[] { "viewer", "editor" })
                {
                    var caller = principal == "viewer" ? _viewer : _editor;
                    using var response = await caller.SendAsync(new HttpMethod(method), path, _host.BodyFor(route, method), workspace: team, ifMatch: method is "PATCH" or "PUT" ? "\"0\"" : null);
                    var code = await SecurityHost.CodeOfAsync(response);
                    var expected = Expected(principal, security);
                    if (!Matches(expected, response.StatusCode, code))
                    {
                        failures.Add($"{method} {route.Pattern} ({security.ResourceKind}, {security.Permission}) as {principal}: expected {expected}, got {(int)response.StatusCode} {code}");
                    }
                }
            }
        }

        failures.Should().BeEmpty();
    }

    // The answer for a viewer or an editor: the tenant's own permissions by role; a resource shared with the tenant and
    // owned by its owner by the role matrix (read for all, edit for editors, delete and sharing for its owner and the
    // tenant's admins).
    private static string Expected(string principal, PermissionEndpoint security) => security.ResourceKind switch
    {
        ResourceRef.WorkspaceKind => Array.IndexOf(_ranks, principal) >= Array.IndexOf(_ranks, _workspaceLevel[security.Permission]) ? "through" : "403",
        _ => security.Permission switch
        {
            Permission.Read => "through",
            Permission.Create or Permission.Edit => principal == "editor" ? "through" : "403",
            _ => "403",
        },
    };

    private static bool Matches(string expected, HttpStatusCode status, string? code) => expected switch
    {
        "403" => status == HttpStatusCode.Forbidden && code == PermissionErrorCodes.Forbidden,
        "404" => status == HttpStatusCode.NotFound && code == PermissionErrorCodes.NotFound,
        _ => status != HttpStatusCode.Unauthorized && code is not (PermissionErrorCodes.Forbidden or PermissionErrorCodes.NotFound),
    };

    // The route's path with a resource of its kind seeded in the team, and placeholders for the other values.
    private async Task<string> PathAsync(string pattern, string kind, TenantId team)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["workspaceId"] = team.ToString(), ["userId"] = _viewer.User.ToString() };
        switch (kind)
        {
            case "dataset":
                values["datasetId"] = (await KnowledgeSeeds.DatasetAsync(_owner, team, "workspace")).Id;
                break;
            case "document":
                values["documentId"] = (await DocumentSeeds.UploadAsync(_owner, team)).Document;
                break;
            case "memory":
                values["memoryId"] = (await MemorySeeds.MemoryAsync(_host, _owner, team)).Id.ToString();
                break;
        }

        return RouteValue().Replace(pattern, match => values.TryGetValue(match.Groups["name"].Value, out var value) ? value : match.Groups["name"].Value switch
        {
            "number" => "1",
            "token" => "not-a-token",
            "name" => ApiSettings.ManagementPerMinute.Name,
            _ when match.Value.Contains(":guid", StringComparison.Ordinal) || match.Groups["name"].Value.EndsWith("Id", StringComparison.Ordinal) => Guid.Empty.ToString(),
            _ => "x",
        });
    }

    [GeneratedRegex(@"\{\*{0,2}(?<name>\w+)(:[^}]*)?\}")]
    private static partial Regex RouteValue();
}
