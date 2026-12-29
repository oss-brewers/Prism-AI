using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Kernel;
using Prism.Studio.TestSupport;
using Prism.Workflows.Dsl.Hosting;

namespace Prism.Studio.Host.Tests;

/// <summary>T12.1 (STU-DEP-3): the host maps Prism AI Workflow's routes that describe its document format under a workspace, behind Studio's
/// authorisation. A caller who is not signed in, or who lacks a builder's permission, is refused; a builder is served the schema, the node kinds and
/// the functions, and a document is validated against the host's own catalogue. They are left out of Studio's OpenAPI description.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class WorkflowFormatRouteTests(PostgreSqlFixture postgres)
{
    private const string Builder = "format-builder-0123456789abcdef", Viewer = "format-viewer-0123456789abcdef";

    private const string Base = "/api/v1/workspaces/acme/workflow/dsl/";

    private const string Document = """
        { "dsl": "prism.workflow/1.0", "name": "greet", "version": "1.0.0", "start": "shape",
          "nodes": [ { "id": "shape", "kind": "transform", "set": { "greeting": "$ctx.name" } } ] }
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<WebApplication> StartAsync()
    {
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", "design,apps"),
            ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", app),
            ("Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Agents:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Studio:Development:Keys:0:Key", Builder), ("Prism:Studio:Development:Keys:0:Workspace", "acme"),
            ("Prism:Studio:Development:Keys:0:Subject", "user:bea"), ("Prism:Studio:Development:Keys:0:Role", "Builder"),
            ("Prism:Studio:Development:Keys:1:Key", Viewer), ("Prism:Studio:Development:Keys:1:Workspace", "acme"),
            ("Prism:Studio:Development:Keys:1:Subject", "user:vic"), ("Prism:Studio:Development:Keys:1:Role", "Viewer"));
        builder.AddPrismStudioHost();
        var host = builder.Build();
        host.MapPrismStudioHost();
        await host.StartAsync(Ct);
        return host;
    }

    private static async Task<(HttpStatusCode Status, string Body, string? ContentType)> SendAsync(HttpClient client, HttpMethod method, string route, string? key, string? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(Base + route, UriKind.Relative));
        if (key is not null)
        {
            request.Headers.Authorization = new("Bearer", key);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct), response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_caller_without_the_permission_is_refused_and_a_builder_is_served()
    {
        await using var host = await StartAsync();
        var client = host.GetTestClient();

        var (anonymous, problem, _) = await SendAsync(client, HttpMethod.Get, "schema", null);
        anonymous.Should().Be(HttpStatusCode.Unauthorized, problem);
        problem.Should().Contain("studio.auth.required");

        foreach (var (method, route, body) in new[] { (HttpMethod.Get, "schema", (string?)null), (HttpMethod.Get, "nodes", null), (HttpMethod.Get, "functions", null), (HttpMethod.Post, "validate", Document) })
        {
            var (refused, why, _) = await SendAsync(client, method, route, Viewer, body);
            refused.Should().Be(HttpStatusCode.Forbidden, $"{method} {route}: {why}");
            why.Should().Contain("studio.auth.forbidden");
        }

        var (served, schema, type) = await SendAsync(client, HttpMethod.Get, "schema", Builder);
        served.Should().Be(HttpStatusCode.OK, schema);
        type.Should().Be("application/schema+json");
        schema.Should().Contain("prism.workflow/1.0");

        var (_, nodes, _) = await SendAsync(client, HttpMethod.Get, "nodes", Builder);
        JsonElement.Parse(nodes).GetProperty("builtIn").EnumerateArray().Select(k => k.GetString()).Should().Contain(["llm", "http", "approval"]);
        var (_, functions, _) = await SendAsync(client, HttpMethod.Get, "functions", Builder);
        JsonElement.Parse(functions).EnumerateArray().Select(f => f.GetProperty("name").GetString()).Should().Contain("coalesce");

        var (validated, result, _) = await SendAsync(client, HttpMethod.Post, "validate", Builder, Document);
        validated.Should().Be(HttpStatusCode.OK, result);
        JsonElement.Parse(result).GetProperty("valid").GetBoolean().Should().BeTrue(result);
        var (_, broken, _) = await SendAsync(client, HttpMethod.Post, "validate", Builder, "{ \"dsl\": \"prism.workflow/1.0\" }");
        JsonElement.Parse(broken).GetProperty("valid").GetBoolean().Should().BeFalse();

        var description = await client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative), Ct);
        description.Should().NotContain("/workflow/dsl/", "they are Prism AI Workflow's routes, described by its own schema");
        await host.StopAsync(Ct);
    }
}

/// <summary>Where the routes are composed: with the design role over the components in process, once.</summary>
public sealed class WorkflowFormatCompositionTests
{
    [Fact]
    public void The_registry_is_registered_once_and_only_where_builders_are_served_by_components_in_process()
    {
        var services = new ServiceCollection();
        services.AddWorkflowFormatRoutes().AddWorkflowFormatRoutes();
        services.Count(d => d.ServiceType == typeof(DslRegistry)).Should().Be(1);

        var design = HostCompositionTests.Builder(("Prism:Studio:Host:Roles", "design"), ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=localhost;Database=unused"));
        design.AddPrismStudioHost();
        design.Services.Count(d => d.ServiceType == typeof(DslRegistry)).Should().Be(1);

        var apps = HostCompositionTests.Builder(("Prism:Studio:Host:Roles", "apps"), ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=localhost;Database=unused"));
        apps.AddPrismStudioHost();
        apps.Services.Any(d => d.ServiceType == typeof(DslRegistry)).Should().BeFalse("the apps role serves no builder");
    }
}

/// <summary>The routes' own authorisation, without a database: the permission filter over Prism AI Workflow's routes, for each role.</summary>
public sealed class WorkflowFormatAuthorisationTests
{
    private sealed class Caller : Workspaces.IWorkspaceContext
    {
        public WorkspaceId? Current => new("acme");

        public Principal? Principal { get; set; }

        public WorkspaceRole? Role { get; set; }
    }

    [Theory]
    [InlineData(WorkspaceRole.Viewer, HttpStatusCode.Forbidden)]
    [InlineData(WorkspaceRole.Builder, HttpStatusCode.OK)]
    [InlineData(WorkspaceRole.Admin, HttpStatusCode.OK)]
    public async Task A_role_without_the_permission_is_refused_and_one_with_it_is_served(WorkspaceRole role, HttpStatusCode expected)
    {
        var caller = new Caller { Principal = new Principal(new WorkspaceId("acme"), "user:pat", PrincipalKind.User), Role = role };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<Workspaces.IWorkspaceContext>(caller);
        builder.Services.AddWorkflowFormatRoutes();
        await using var app = builder.Build();
        app.MapWorkflowFormatRoutes();
        await app.StartAsync(TestContext.Current.CancellationToken);
        var client = app.GetTestClient();

        foreach (var route in new[] { "schema", "nodes", "functions", "documents" })
        {
            using var response = await client.GetAsync(new Uri("/api/v1/workspaces/acme/workflow/dsl/" + route, UriKind.Relative), TestContext.Current.CancellationToken);
            response.StatusCode.Should().Be(expected, route);
        }

        caller.Principal = new Principal(new WorkspaceId("acme"), "key:ci", PrincipalKind.Service);
        using var key = await client.GetAsync(new Uri("/api/v1/workspaces/acme/workflow/dsl/schema", UriKind.Relative), TestContext.Current.CancellationToken);
        key.StatusCode.Should().Be(HttpStatusCode.Forbidden, "an API key is no builder");
        await app.StopAsync(TestContext.Current.CancellationToken);
    }
}
