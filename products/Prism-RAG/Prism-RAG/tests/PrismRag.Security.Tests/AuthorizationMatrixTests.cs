using System.Net;
using System.Text.RegularExpressions;
using PrismRag.Abstractions.Access;
using PrismRag.Access.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Security.Tests;

/// <summary>
/// The authorization matrix (design document 07, section 3.2), generated from the routes of the running API host:
/// every route that declares a permission is called as every kind of principal, and the answer must be the one the
/// role matrix of product document 02, section 1.1 predicts. A route that declares nothing fails the suite.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed partial class AuthorizationMatrixTests(PostgresFixture server) : IAsyncLifetime
{
    // The least role each permission needs on the workspace, as the product's role matrix states it.
    private static readonly Dictionary<Permission, string> _leastRole = new()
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

    private SecurityHost _host = null!;
    private Caller _owner = null!;
    private Caller _admin = null!;
    private Caller _editor = null!;
    private Caller _viewer = null!;
    private Caller _stranger = null!;
    private Caller _anonymous = null!;

    private Caller _administrator = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await SecurityHost.StartAsync(server);
        _administrator = await _host.AdministratorAsync();
        _owner = await _host.SignUpAsync("owner");
        _admin = await _host.SignUpAsync("admin");
        _editor = await _host.SignUpAsync("editor");
        _viewer = await _host.SignUpAsync("viewer");
        _stranger = await _host.SignUpAsync("stranger");
        _anonymous = await _host.AnonymousAsync();
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public void Every_route__declares_what_it_requires()
    {
        EndpointSecurityMetadata.Undeclared(_host.DataSources).Should().BeEmpty();

        // The product's rule reads the routes under /api, /openai and /mcp only; the REST API is under /rag (C6.6).
        _host.Routes.Where(route => route.Security is null).Select(route => $"{string.Join(",", route.Methods)} {route.Pattern}")
            .Should().BeEmpty("every route of the API declares what it requires");
    }

    [Fact]
    public async Task Permission_routes__answer_every_principal_as_the_role_matrix_predicts()
    {
        var failures = new List<string>();
        var routes = _host.Routes.Where(route => route.Security is PermissionEndpoint { ResourceKind: ResourceRef.WorkspaceKind }).ToList();
        routes.Should().NotBeEmpty();
        foreach (var route in routes)
        {
            var permission = ((PermissionEndpoint)route.Security!).Permission;
            foreach (var method in route.Methods)
            {
                foreach (var principal in new[] { "anonymous", "stranger", "key", "viewer", "editor", "admin", "owner" })
                {
                    // A workspace of its own for every call, so that a call that is allowed and changes it changes nothing for the next.
                    var team = await SecurityHost.TeamAsync(_owner, "Team", (_admin, "admin"), (_editor, "editor"), (_viewer, "viewer"));
                    var path = await FillAsync(route.Pattern, team);
                    var caller = principal switch
                    {
                        "anonymous" => _anonymous,
                        "stranger" => _stranger,
                        "key" => await _host.KeyAsync(_owner, team, WrongScope(route)),
                        "viewer" => _viewer,
                        "editor" => _editor,
                        "admin" => _admin,
                        _ => _owner,
                    };

                    // The team is named in the header too, for the routes that act in the workspace of the request.
                    using var response = await caller.SendAsync(new HttpMethod(method), path, _host.BodyFor(route, method), workspace: team);
                    var code = await SecurityHost.CodeOfAsync(response);
                    var expected = Expected(principal, permission);
                    if (!Matches(expected, response.StatusCode, code))
                    {
                        failures.Add($"{method} {route.Pattern} as {principal}: expected {expected}, got {(int)response.StatusCode} {code}");
                    }
                }
            }
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task Dataset_routes__answer_every_principal_as_the_role_matrix_predicts_for_a_shared_dataset()
    {
        var failures = new List<string>();
        var routes = _host.Routes.Where(route => route.Security is PermissionEndpoint { ResourceKind: "dataset" }).ToList();
        routes.Should().NotBeEmpty();
        foreach (var route in routes)
        {
            var permission = ((PermissionEndpoint)route.Security!).Permission;
            foreach (var method in route.Methods)
            {
                foreach (var principal in new[] { "anonymous", "stranger", "key", "viewer", "editor", "admin", "owner" })
                {
                    // A dataset of its own for every call, shared with its workspace and owned by the workspace's owner.
                    var team = await SecurityHost.TeamAsync(_owner, "Team", (_admin, "admin"), (_editor, "editor"), (_viewer, "viewer"));
                    var (dataset, _) = await KnowledgeSeeds.DatasetAsync(_owner, team, "workspace");
                    var path = RouteValue().Replace(route.Pattern.Replace("{datasetId}", dataset, StringComparison.Ordinal), match => match.Groups["name"].Value switch
                    {
                        "uploadId" => Guid.Empty.ToString(),
                        "number" => "1",
                        _ when match.Value.Contains(":guid", StringComparison.Ordinal) => Guid.Empty.ToString(),
                        _ => "x",
                    });
                    var caller = principal switch
                    {
                        "anonymous" => _anonymous,
                        "stranger" => _stranger,
                        "key" => await _host.KeyAsync(_owner, team, WrongScope(route)),
                        "viewer" => _viewer,
                        "editor" => _editor,
                        "admin" => _admin,
                        _ => _owner,
                    };

                    // A change carries an entity tag, so that the permission filter, not the missing tag, answers.
                    using var response = await caller.SendAsync(new HttpMethod(method), path, _host.BodyFor(route, method), workspace: team, ifMatch: method == "PATCH" ? "\"0\"" : null);
                    var code = await SecurityHost.CodeOfAsync(response);
                    var expected = ExpectedForSharedResource(principal, permission);
                    if (!Matches(expected, response.StatusCode, code))
                    {
                        failures.Add($"{method} {route.Pattern} as {principal}: expected {expected}, got {(int)response.StatusCode} {code}");
                    }
                }
            }
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task Memory_routes__answer_every_principal_as_the_role_matrix_predicts_for_a_shared_memory()
    {
        var failures = new List<string>();
        var routes = _host.Routes.Where(route => route.Security is PermissionEndpoint { ResourceKind: "memory" }).ToList();
        routes.Should().NotBeEmpty();
        foreach (var route in routes)
        {
            var permission = ((PermissionEndpoint)route.Security!).Permission;
            foreach (var method in route.Methods)
            {
                foreach (var principal in new[] { "anonymous", "stranger", "key", "viewer", "editor", "admin", "owner" })
                {
                    // A memory of its own for every call, shared with its workspace and owned by the workspace's owner.
                    var team = await SecurityHost.TeamAsync(_owner, "Team", (_admin, "admin"), (_editor, "editor"), (_viewer, "viewer"));
                    var (memory, _) = await MemorySeeds.MemoryAsync(_host, _owner, team);
                    var path = RouteValue().Replace(route.Pattern.Replace("{memoryId:guid}", memory.ToString(), StringComparison.Ordinal), match => match.Value.Contains(":guid", StringComparison.Ordinal) ? Guid.Empty.ToString() : "x");
                    var caller = principal switch
                    {
                        "anonymous" => _anonymous,
                        "stranger" => _stranger,
                        "key" => await _host.KeyAsync(_owner, team, WrongScope(route)),
                        "viewer" => _viewer,
                        "editor" => _editor,
                        "admin" => _admin,
                        _ => _owner,
                    };

                    using var response = await caller.SendAsync(new HttpMethod(method), path, _host.BodyFor(route, method), workspace: team);
                    var code = await SecurityHost.CodeOfAsync(response);
                    var expected = ExpectedForSharedResource(principal, permission);
                    if (!Matches(expected, response.StatusCode, code))
                    {
                        failures.Add($"{method} {route.Pattern} as {principal}: expected {expected}, got {(int)response.StatusCode} {code}");
                    }
                }
            }
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task Document_routes__answer_every_principal_as_the_role_matrix_predicts_for_a_document_of_a_shared_dataset()
    {
        var failures = new List<string>();
        var routes = _host.Routes.Where(route => route.Security is PermissionEndpoint { ResourceKind: "document" }).ToList();
        routes.Should().NotBeEmpty();
        foreach (var route in routes)
        {
            var permission = ((PermissionEndpoint)route.Security!).Permission;
            foreach (var method in route.Methods)
            {
                foreach (var principal in new[] { "anonymous", "stranger", "key", "viewer", "editor", "admin", "owner" })
                {
                    // A document of its own for every call, in a dataset shared with its tenant and owned by the tenant's owner.
                    var team = await SecurityHost.TeamAsync(_owner, "Team", (_admin, "admin"), (_editor, "editor"), (_viewer, "viewer"));
                    var (_, document, _) = await DocumentSeeds.UploadAsync(_owner, team);
                    var path = route.Pattern.Replace("{documentId}", document, StringComparison.Ordinal);
                    var caller = principal switch
                    {
                        "anonymous" => _anonymous,
                        "stranger" => _stranger,
                        "key" => await _host.KeyAsync(_owner, team, WrongScope(route)),
                        "viewer" => _viewer,
                        "editor" => _editor,
                        "admin" => _admin,
                        _ => _owner,
                    };

                    using var response = await caller.SendAsync(new HttpMethod(method), path, _host.BodyFor(route, method), workspace: team, ifMatch: method == "PATCH" ? "\"0\"" : null);
                    var code = await SecurityHost.CodeOfAsync(response);
                    var expected = ExpectedForSharedResource(principal, permission);
                    if (!Matches(expected, response.StatusCode, code))
                    {
                        failures.Add($"{method} {route.Pattern} as {principal}: expected {expected}, got {(int)response.StatusCode} {code}");
                    }
                }
            }
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task A_private_dataset__does_not_exist_for_any_member_but_its_owner()
    {
        var team = await SecurityHost.TeamAsync(_owner, "Team", (_admin, "admin"), (_editor, "editor"), (_viewer, "viewer"));
        var (dataset, _) = await KnowledgeSeeds.DatasetAsync(_editor, team);
        var failures = new List<string>();
        foreach (var (caller, expected) in new[] { (_owner, HttpStatusCode.NotFound), (_admin, HttpStatusCode.NotFound), (_viewer, HttpStatusCode.NotFound), (_editor, HttpStatusCode.OK) })
        {
            using var response = await caller.SendAsync(HttpMethod.Get, $"/rag/v1/datasets/{dataset}", workspace: team);
            if (response.StatusCode != expected)
            {
                failures.Add($"{caller.Name}: expected {(int)expected}, got {(int)response.StatusCode}");
            }
        }

        failures.Should().BeEmpty();
    }

    // A scope the route does not require, so that a key that holds only it is refused for its scope.
    private static string WrongScope(EndpointSecurityMetadata route) =>
        route.Security is PermissionEndpoint { Scope: "agents:run" } ? "datasets:read" : "agents:run";
    // A shared dataset, document or memory, owned by the workspace's owner: every member reads it, editors edit it, and its owner and the
    // workspace's admins delete it or change its sharing (design document 07, section 3).
    private static string ExpectedForSharedResource(string principal, Permission permission) => principal switch
    {
        "anonymous" => "401",
        "stranger" => "404",
        "key" => "403",
        _ => permission switch
        {
            Permission.Read => "through",
            Permission.Create or Permission.Edit => principal is "editor" or "admin" or "owner" ? "through" : "403",
            _ => principal is "admin" or "owner" ? "through" : "403",
        },
    };

    [Fact]
    public async Task Signed_in_routes__refuse_an_anonymous_caller_and_admit_a_signed_in_one()
    {
        var failures = new List<string>();
        foreach (var route in _host.Routes.Where(route => route.Security is SignedInEndpoint))
        {
            foreach (var method in route.Methods)
            {
                var path = await FillAsync(route.Pattern, await SecurityHost.TeamAsync(_owner, "Team"));
                using var anonymous = await _anonymous.SendAsync(new HttpMethod(method), path);
                using var signedIn = await _stranger.SendAsync(new HttpMethod(method), path);
                if (anonymous.StatusCode != HttpStatusCode.Unauthorized)
                {
                    failures.Add($"{method} {route.Pattern} anonymous: expected 401, got {(int)anonymous.StatusCode}");
                }

                if (signedIn.StatusCode == HttpStatusCode.Unauthorized)
                {
                    failures.Add($"{method} {route.Pattern} signed in: expected anything but 401");
                }
            }
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task Platform_administration_routes__admit_platform_administrators_only()
    {
        var failures = new List<string>();
        var routes = _host.Routes.Where(route => route.Security is PlatformAdminEndpoint).ToList();
        routes.Should().NotBeEmpty();
        foreach (var route in routes)
        {
            foreach (var method in route.Methods)
            {
                var path = await FillAsync(route.Pattern, default);
                using var anonymous = await _anonymous.SendAsync(new HttpMethod(method), path);
                using var member = await _owner.SendAsync(new HttpMethod(method), path);
                using var administrator = await _administrator.SendAsync(new HttpMethod(method), path);
                if (anonymous.StatusCode != HttpStatusCode.Unauthorized)
                {
                    failures.Add($"{method} {route.Pattern} anonymous: expected 401, got {(int)anonymous.StatusCode}");
                }

                if (member.StatusCode != HttpStatusCode.Forbidden)
                {
                    failures.Add($"{method} {route.Pattern} as a workspace owner: expected 403, got {(int)member.StatusCode}");
                }

                if (administrator.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    failures.Add($"{method} {route.Pattern} as the administrator: got {(int)administrator.StatusCode}");
                }
            }
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task Anonymous_routes__admit_a_caller_without_a_credential()
    {
        var failures = new List<string>();
        foreach (var route in _host.Routes.Where(route => route.Security is AnonymousEndpoint))
        {
            foreach (var method in route.Methods)
            {
                using var response = await (await _host.AnonymousAsync()).SendAsync(new HttpMethod(method), await FillAsync(route.Pattern, default));
                // A route may refuse what it is sent (a wrong password is a 401), but never for want of a session.
                var code = await SecurityHost.CodeOfAsync(response);
                if (code is AccessErrorCodes.CredentialRequired or PermissionErrorCodes.Forbidden or PermissionErrorCodes.NotFound)
                {
                    failures.Add($"{method} {route.Pattern}: an anonymous caller got {(int)response.StatusCode} {code}");
                }
            }
        }

        failures.Should().BeEmpty();
    }

    // The answer a principal must get: refused before the handler (401, 403 or 404 from the permission filter), or let through.
    private static string Expected(string principal, Permission permission) => principal switch
    {
        "anonymous" => "401",
        "stranger" => "404",
        "key" => "403",
        _ => Array.IndexOf(_ranks, principal) >= Array.IndexOf(_ranks, _leastRole[permission]) ? "through" : "403",
    };

    private static bool Matches(string expected, HttpStatusCode status, string? code) => expected switch
    {
        "401" => status == HttpStatusCode.Unauthorized,
        "403" => status == HttpStatusCode.Forbidden && code == PermissionErrorCodes.Forbidden,
        "404" => status == HttpStatusCode.NotFound && code is PermissionErrorCodes.NotFound or Infrastructure.Tenancy.WorkspaceResolutionCodes.NotMember,
        _ => status != HttpStatusCode.Unauthorized && code is not (PermissionErrorCodes.Forbidden or PermissionErrorCodes.NotFound),
    };

    // Route values: the workspace given, its viewer as the member, and placeholders for the rest.
    private async Task<string> FillAsync(string pattern, TenantId workspace)
    {
        await Task.CompletedTask;
        return RouteValue().Replace(pattern, match => match.Groups["name"].Value switch
        {
            "workspaceId" => workspace.ToString(),
            "userId" => _viewer.User.ToString(),
            "keyId" or "operationId" or "fileId" or "folderId" or "dataSourceId" or "linkId" or "subscriptionId" or "deliveryId" or "deadLetterId" or "exportId" => Guid.Empty.ToString(),
            "token" => "not-a-token",
            "name" => ApiSettings.ManagementPerMinute.Name,
            _ when match.Value.Contains(":guid", StringComparison.Ordinal) => Guid.Empty.ToString(),
            // A value its constraint accepts, so that the route is reached and decides; another is routing's plain 404.
            _ when match.Value.Contains(":int", StringComparison.Ordinal) => "1",
            _ => "x",
        });
    }

    [GeneratedRegex(@"\{\*{0,2}(?<name>\w+)(:[^}]*)?\}")]
    private static partial Regex RouteValue();
}
