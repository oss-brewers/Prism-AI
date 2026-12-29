using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Planes;
using Prism.Studio.Planes.Http;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Host.Tests;

/// <summary>T10.5, L09, section 7, L11, section 2: a split runtime without the Apps module reads a run's identity and records its passages on the apps
/// part's runtime routes. A runtime host that reads its artefacts over HTTP and composes no module resolves <see cref="HttpRunIdentities"/> and
/// <see cref="HttpRunPassages"/>; a host with the Apps module keeps its own over Studio's schema.</summary>
public sealed class RunReadersCompositionTests
{
    private static readonly (string, string)[] RuntimeOverHttp =
    [
        ("Prism:Studio:Host:Roles", "runtime"), ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
        ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=localhost;Database=unused"),
        ("Prism:Studio:Artefacts:Reader", "Http"), ("Prism:Studio:Artefacts:DesignPart", "http://design:8080/"), ("Prism:Studio:Artefacts:Subject", "runtime-1"),
    ];

    [Fact]
    public void A_runtime_alone_that_reads_artefacts_over_HTTP_reads_a_runs_identity_and_passages_from_the_apps_part()
    {
        var builder = HostCompositionTests.Builder([.. RuntimeOverHttp, ("Prism:Studio:Artefacts:AppsPart", "http://apps:8080/")]);
        builder.AddPrismStudioHost();
        using var provider = builder.Services.BuildServiceProvider();
        provider.GetRequiredService<IRunIdentities>().Should().BeOfType<HttpRunIdentities>();
        provider.GetRequiredService<IRunPassages>().Should().BeOfType<HttpRunPassages>("not the passages on the runtime's own schema, which the apps part never reads");
        var options = provider.GetRequiredService<HttpRunReaderOptions>();
        options.AppsPart.Should().Be(new Uri("http://apps:8080/"));
        options.Subject.Should().Be("runtime-1");
    }

    [Fact]
    public void Without_an_apps_parts_address_the_design_parts_is_taken_for_parts_served_together()
    {
        var builder = HostCompositionTests.Builder(RuntimeOverHttp);
        builder.AddPrismStudioHost();
        using var provider = builder.Services.BuildServiceProvider();
        provider.GetRequiredService<HttpRunReaderOptions>().AppsPart.Should().Be(new Uri("http://design:8080/"));
    }

    [Fact]
    public void A_runtime_on_Studios_schema_or_beside_the_Apps_module_keeps_its_own()
    {
        var onSchema = HostCompositionTests.Builder(("Prism:Studio:Host:Roles", "runtime"), ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=localhost;Database=unused"));
        onSchema.AddPrismStudioHost();
        onSchema.Services.Last(d => d.ServiceType == typeof(IRunPassages)).ImplementationType.Should().Be<PostgreSqlRunPassages>();
        onSchema.Services.Should().NotContain(d => d.ServiceType == typeof(HttpRunIdentities));

        var beside = HostCompositionTests.Builder([.. RuntimeOverHttp.Where(s => s.Item1 != "Prism:Studio:Host:Roles"), ("Prism:Studio:Host:Roles", "apps,runtime")]);
        beside.AddPrismStudioHost();
        beside.Services.Last(d => d.ServiceType == typeof(IRunIdentities)).ImplementationType.Should().Be<Apps.Running.RunIdentities>();
        beside.Services.Last(d => d.ServiceType == typeof(IRunPassages)).ImplementationType.Should().Be<PostgreSqlRunPassages>();
    }
}

/// <summary>T10.5, L09, section 7: the runtime's routes of the apps part, end to end: a runtime host alone, reading its artefacts over HTTP, records a
/// run's passages where the apps part's turn reads them, and retrieves as the run's person with their groups or as its app with its scope. A subject
/// not on <c>Prism:Studio:Artefacts:RuntimeHosts</c> is refused, and a workspace's run is never read under another's path.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RunRuntimeRoutesTests(PostgreSqlFixture postgres)
{
    private const string RuntimeHost = "runtime-1";
    private static readonly WorkspaceId Acme = new("acme");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The identities of the apps part, as RunIdentities answers them from a run's link (its own tests hold that).
    private sealed class Identities : IRunIdentities
    {
        public ValueTask<RunIdentity?> FindAsync(WorkspaceId workspace, RunId run, CancellationToken ct) => ValueTask.FromResult(run.Value switch
        {
            "run_user" => new RunIdentity(new Principal(workspace, "user:ana", PrincipalKind.User) { Groups = ["approvers"] }.WithPermissions(["reader"])),
            "run_app" => new RunIdentity(new Principal(workspace, "app:7", PrincipalKind.App).WithPermissions(["dataset.read"])) { Datasets = ["ds-1"] },
            _ => null,
        });
    }

    private static async Task<WebApplication> StartAsync(string connection, string roles, HttpPlaneHandler? handler = null, params (string, string)[] more)
    {
        var builder = HostCompositionTests.Builder([
            ("Prism:Studio:Host:Roles", roles),
            ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", connection),
            ("Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Agents:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Studio:Runtime:ContentKey", Convert.ToBase64String(new byte[32])),
            .. more]);
        if (handler is not null)
        {
            builder.Services.AddSingleton(handler);
        }

        builder.AddPrismStudioHost();
        if (roles == "apps")
        {
            builder.Services.Replace(ServiceDescriptor.Singleton<IRunIdentities>(new Identities()));
        }
        var host = builder.Build();
        host.MapPrismStudioHost();
        await host.StartAsync(Ct);
        return host;
    }

    private static Task<WebApplication> StartAppsPartAsync(string connection) => StartAsync(connection, "apps", null, ("Prism:Studio:Artefacts:RuntimeHosts:0", RuntimeHost));

    private static async Task<HttpResponseMessage> SendAsync(WebApplication host, HttpMethod method, string path, Principal? caller, string? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        if (caller is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await host.Services.GetRequiredService<IServiceTokenSource>().MintAsync(caller, RunRuntimeRoutesAudience, Ct));
        }

        return await host.GetTestClient().SendAsync(request, Ct);
    }

    private const string RunRuntimeRoutesAudience = HttpRunReaderOptions.Audience;

    private static Principal Runtime(WorkspaceId workspace, string subject = RuntimeHost) => new(workspace, subject, PrincipalKind.Service);

    [Fact]
    public async Task A_runtime_alone_records_a_runs_passages_where_the_apps_part_reads_them_and_retrieves_as_the_runs_identity()
    {
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        await using var apps = await StartAppsPartAsync(app);
        await using var runtime = await StartAsync(app, "runtime", new HttpPlaneHandler(apps.GetTestServer().CreateHandler()),
            ("Prism:Studio:Artefacts:Reader", "Http"), ("Prism:Studio:Artefacts:DesignPart", "http://design.invalid/"),
            ("Prism:Studio:Artefacts:AppsPart", "http://apps.test/"), ("Prism:Studio:Artefacts:Subject", RuntimeHost));

        var written = runtime.Services.GetRequiredService<IRunPassages>();
        written.Should().BeOfType<HttpRunPassages>();
        await written.AddAsync(Acme, new RunId("run_1"), [new RunPassage(2, "main", "c2"), new RunPassage(1, "main", "c1") { Ref = "h1" }], Ct);
        await written.AddAsync(Acme, new RunId("run_1"), [new RunPassage(1, "other", "c9")], Ct);

        var read = await apps.Services.GetRequiredService<IRunPassages>().ListAsync(Acme, new RunId("run_1"), Ct);
        read.Should().Equal([new RunPassage(1, "main", "c1") { Ref = "h1" }, new RunPassage(2, "main", "c2")], "the apps part's turn reads what the runtime recorded, a number keeping what it was first");
        (await written.ListAsync(Acme, new RunId("run_1"), Ct)).Should().Equal(read);
        (await written.ListAsync(Acme, new RunId("run_none"), Ct)).Should().BeEmpty();

        var identities = runtime.Services.GetRequiredService<IRunIdentities>();
        identities.Should().BeOfType<HttpRunIdentities>();
        var person = await identities.FindAsync(Acme, new RunId("run_user"), Ct);
        person!.Principal.Subject.Should().Be("user:ana");
        person.Principal.Workspace.Should().Be(Acme);
        person.Principal.Groups.Should().Equal("approvers");
        person.Principal.Permissions.Should().BeEquivalentTo(["reader"]);
        var appRun = await identities.FindAsync(Acme, new RunId("run_app"), Ct);
        appRun!.Principal.Kind.Should().Be(PrincipalKind.App);
        appRun.Datasets.Should().Equal("ds-1");
        (await identities.FindAsync(Acme, new RunId("run_none"), Ct)).Should().BeNull("a run Studio did not start acts for no one");
    }

    [Fact]
    public async Task A_subject_not_on_the_list_a_caller_without_a_token_and_another_workspaces_path_are_refused()
    {
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        await using var apps = await StartAppsPartAsync(app);
        using (var stranger = await SendAsync(apps, HttpMethod.Get, "/api/v1/runtime/runs/acme/run_user/identity", Runtime(Acme, "runtime-9")))
        {
            stranger.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        using (var anonymous = await SendAsync(apps, HttpMethod.Post, "/api/v1/runtime/runs/acme/run_1/passages", null, """{"passages":[]}"""))
        {
            anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        using (var crossed = await SendAsync(apps, HttpMethod.Get, "/api/v1/runtime/runs/globex/run_user/identity", Runtime(Acme)))
        {
            crossed.StatusCode.Should().Be(HttpStatusCode.Forbidden, "the token is of acme, the path of globex");
        }

        using (var none = await SendAsync(apps, HttpMethod.Get, "/api/v1/runtime/runs/acme/run_none/identity", Runtime(Acme)))
        {
            none.StatusCode.Should().Be(HttpStatusCode.NoContent, "a run without identity is never a 404, which says the address is not an apps part's");
        }

        await apps.Services.GetRequiredService<IRunPassages>().AddAsync(Acme, new RunId("run_1"), [new RunPassage(1, "main", "c1")], Ct);
        using var elsewhere = await SendAsync(apps, HttpMethod.Get, "/api/v1/runtime/runs/globex/run_1/passages", Runtime(new WorkspaceId("globex")));
        elsewhere.StatusCode.Should().Be(HttpStatusCode.OK);
        (await elsewhere.Content.ReadAsStringAsync(Ct)).Should().Be("""{"passages":[]}""", "globex has no passages of that run, whatever acme has");
    }

    [Fact]
    public async Task Passages_the_schema_cannot_hold_are_refused()
    {
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        await using var apps = await StartAppsPartAsync(app);
        string[] bodies =
        [
            """{"passages":[{"number":0,"binding":"main","chunk":"c"}]}""",
            """{"passages":[{"number":1,"binding":"Main!","chunk":"c"}]}""",
            """{"passages":[{"number":1,"binding":"main"}]}""",
            $$"""{"passages":[{"number":1,"binding":"main","chunk":"{{new string('c', 501)}}"}]}""",
            """{"items":[]}""",
            "not json",
        ];
        foreach (var body in bodies)
        {
            using var refused = await SendAsync(apps, HttpMethod.Post, "/api/v1/runtime/runs/acme/run_1/passages", Runtime(Acme), body);
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
            (await refused.Content.ReadAsStringAsync(Ct)).Should().Contain("studio.validation");
        }

        (await apps.Services.GetRequiredService<IRunPassages>().ListAsync(Acme, new RunId("run_1"), Ct)).Should().BeEmpty();
    }
}
