using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Artefacts;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Planes;
using Prism.Studio.Planes.Http;
using Prism.Studio.Runtime;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Host.Tests;

/// <summary>T12.3, L09, section 7: the runtime's routes on a design part that runs alone, with every plane over HTTP. A subject not on
/// <c>Prism:Studio:Artefacts:RuntimeHosts</c> is refused; a workspace's artefact is never served under another's path; a published artefact is
/// immutable and a test artefact's answer expires with it. With the HTTP reader behind the runtime's cache, a version is read once in a process's
/// life (STU-PERF-6), and keeps building while the design part is down (STU-REL-3).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RuntimeRoutesTests(PostgreSqlFixture postgres)
{
    private const string RuntimeHost = "runtime-1", Pin = "0123456789ab";
    private static readonly WorkspaceId Acme = new("acme"), Globex = new("globex");
    private static readonly byte[] Plan = Encoding.UTF8.GetBytes("""{"schema":"prism.studio/agent/1","name":"helper"}""");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PublishedArtefact Artefact(WorkspaceId workspace, string name, string version, DateTimeOffset? expires = null) => new(workspace, new ArtefactRef(ArtefactKind.Agent, name, version))
    {
        Schema = "prism.studio/agent/1",
        Content = Plan,
        ContentHash = Convert.ToHexStringLower(SHA256.HashData(Plan)),
        ExpiresAt = expires,
    };

    private async Task<WebApplication> StartDesignPartAsync()
    {
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", "design"),
            ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", app),
            ("Prism:Studio:Planes:Model:Binding", "Http"), ("Prism:Studio:Planes:Model:Address", "http://runtime.invalid/"),
            ("Prism:Studio:Planes:Agent:Binding", "Http"), ("Prism:Studio:Planes:Agent:Address", "http://runtime.invalid/"),
            ("Prism:Studio:Planes:Run:Binding", "Http"), ("Prism:Studio:Planes:Run:Address", "http://runtime.invalid/"),
            ("Prism:Studio:Artefacts:RuntimeHosts:0", RuntimeHost));
        builder.AddPrismStudioHost();
        var host = builder.Build();
        host.MapPrismStudioHost();
        await host.StartAsync(Ct);
        var writer = new PostgreSqlArtifactWriter(host.Services.GetRequiredService<StudioDataSource>(), TimeProvider.System);
        await writer.AddAsync(Artefact(Acme, "helper", "v1"), Ct);
        await writer.AddAsync(Artefact(Acme, "trial", "t1", DateTimeOffset.UtcNow.AddMinutes(30)), Ct);
        await writer.AddAsync(Artefact(Acme, ArtefactNames.Pinned("pinned", Pin), Pin), Ct);
        return host;
    }

    private static async Task<HttpResponseMessage> GetAsync(WebApplication host, string path, Principal? caller, string audience = HttpArtefactReaderOptions.Audience)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        if (caller is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await host.Services.GetRequiredService<IServiceTokenSource>().MintAsync(caller, audience, Ct));
        }

        return await host.GetTestClient().SendAsync(request, Ct);
    }

    private static Principal Runtime(WorkspaceId workspace, string subject = RuntimeHost) => new(workspace, subject, PrincipalKind.Service);

    [Fact]
    public async Task A_design_part_alone_with_every_plane_over_HTTP_loads_no_component_and_binds_the_HTTP_planes()
    {
        await using var host = await StartDesignPartAsync();
        host.Services.GetRequiredService<IModelPlane>().Should().BeOfType<HttpModelPlane>();
        host.Services.GetRequiredService<IAgentPlane>().Should().BeOfType<HttpAgentPlane>();
        host.Services.GetRequiredService<IRunPlane>().Should().BeOfType<HttpRunPlane>();
        host.Services.GetRequiredService<Infrastructure.Audit.IStudioAuditor>().Should().BeOfType<OutboxAuditor>("audit travels through the outbox to the runtime host");
        host.Services.GetService<Prism.Agents.IAgentRunner>().Should().BeNull();

        // A component reaches the design part at an address of its own network, not the public one the tokens name: the keys are found there.
        using var discovery = await host.GetTestClient().GetAsync(new Uri("http://design-part:8080/.well-known/openid-configuration"), Ct);
        var document = System.Text.Json.JsonElement.Parse(await discovery.Content.ReadAsStringAsync(Ct));
        document.GetProperty("issuer").GetString().Should().Be("https://studio.example");
        document.GetProperty("jwks_uri").GetString().Should().Be("http://design-part:8080/.well-known/jwks.json");
    }

    [Fact]
    public async Task A_runtime_host_reads_a_published_artefact_by_its_reference_and_by_its_pinned_name()
    {
        await using var host = await StartDesignPartAsync();
        using var response = await GetAsync(host, "/api/v1/runtime/artefacts/acme/agent/helper/v1", Runtime(Acme));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsByteArrayAsync(Ct)).Should().Equal(Plan);
        response.Headers.GetValues("X-Content-Hash").Single().Should().Be(Convert.ToHexStringLower(SHA256.HashData(Plan)));
        response.Headers.GetValues("X-Schema").Single().Should().Be("prism.studio/agent/1");
        response.Headers.CacheControl!.ToString().Should().Contain("immutable");
        response.Headers.Contains("X-Expires-At").Should().BeFalse();

        using var pinned = await GetAsync(host, $"/api/v1/runtime/artefacts/acme/agent/{ArtefactNames.Pinned("pinned", Pin)}", Runtime(Acme));
        pinned.StatusCode.Should().Be(HttpStatusCode.OK);
        pinned.Headers.GetValues("X-Artefact-Version").Single().Should().Be(Pin);
        using var unpinned = await GetAsync(host, "/api/v1/runtime/artefacts/acme/agent/helper", Runtime(Acme));
        unpinned.StatusCode.Should().Be(HttpStatusCode.NotFound, "only a pinned name has a single version");
        using var none = await GetAsync(host, "/api/v1/runtime/artefacts/acme/workflow/helper/v1", Runtime(Acme));
        none.StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var blob = await GetAsync(host, $"/api/v1/runtime/blobs/acme/{new string('0', 64)}", Runtime(Acme));
        blob.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_test_artefact_expires_with_it()
    {
        await using var host = await StartDesignPartAsync();
        using var response = await GetAsync(host, "/api/v1/runtime/artefacts/acme/agent/trial/t1", Runtime(Acme));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.Contains("X-Expires-At").Should().BeTrue();
        response.Headers.CacheControl!.ToString().Should().NotContain("immutable");
        response.Headers.CacheControl!.MaxAge.Should().BeLessThanOrEqualTo(TimeSpan.FromMinutes(30));
    }

    [Fact]
    public async Task A_subject_not_on_the_list_or_a_caller_without_a_runtime_token_is_refused()
    {
        await using var host = await StartDesignPartAsync();
        using (var stranger = await GetAsync(host, "/api/v1/runtime/artefacts/acme/agent/helper/v1", Runtime(Acme, "runtime-9")))
        {
            stranger.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        using (var anonymous = await GetAsync(host, "/api/v1/runtime/artefacts/acme/agent/helper/v1", null))
        {
            anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        using (var otherAudience = await GetAsync(host, "/api/v1/runtime/artefacts/acme/agent/helper/v1", Runtime(Acme), audience: "prism-agents"))
        {
            otherAudience.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a token for a component is not a token for the design part");
        }
    }

    [Fact]
    public async Task A_workspaces_artefact_is_not_served_under_another_workspaces_path()
    {
        await using var host = await StartDesignPartAsync();
        using (var crossed = await GetAsync(host, "/api/v1/runtime/artefacts/globex/agent/helper/v1", Runtime(Acme)))
        {
            crossed.StatusCode.Should().Be(HttpStatusCode.Forbidden, "the token is of acme, the path of globex");
        }

        using var elsewhere = await GetAsync(host, "/api/v1/runtime/artefacts/globex/agent/helper/v1", Runtime(Globex));
        elsewhere.StatusCode.Should().Be(HttpStatusCode.NotFound, "globex has no artefact of that name, whatever acme has");
    }
}

/// <summary>T12.3, STU-PERF-6, on the HTTP reader: behind the runtime's cache each version is read from the design part once in a process's life, and
/// a version read once keeps building while the design part is down.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ArtefactReadCountTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_version_is_read_once_and_keeps_being_served_while_the_design_part_is_down()
    {
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", "design"),
            ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", app),
            ("Prism:Studio:Planes:Model:Binding", "Http"), ("Prism:Studio:Planes:Model:Address", "http://runtime.invalid/"),
            ("Prism:Studio:Planes:Agent:Binding", "Http"), ("Prism:Studio:Planes:Agent:Address", "http://runtime.invalid/"),
            ("Prism:Studio:Planes:Run:Binding", "Http"), ("Prism:Studio:Planes:Run:Address", "http://runtime.invalid/"),
            ("Prism:Studio:Artefacts:RuntimeHosts", "runtime-1"));
        builder.AddPrismStudioHost();
        var host = builder.Build();
        host.MapPrismStudioHost();
        await host.StartAsync(Ct);
        var plan = Encoding.UTF8.GetBytes("""{"schema":"prism.studio/agent/1"}""");
        await new PostgreSqlArtifactWriter(host.Services.GetRequiredService<StudioDataSource>(), TimeProvider.System).AddAsync(
            new PublishedArtefact(new WorkspaceId("acme"), new ArtefactRef(ArtefactKind.Agent, "helper", "v1"))
            {
                Schema = "prism.studio/agent/1",
                Content = plan,
                ContentHash = Convert.ToHexStringLower(SHA256.HashData(plan)),
            }, Ct);

        using var http = new HttpPublishedArtifactReader(new HttpArtefactReaderOptions { DesignPart = new Uri("http://design.test/"), Subject = "runtime-1" },
            new HttpPlaneHandler(host.GetTestServer().CreateHandler()), host.Services.GetRequiredService<IServiceTokenSource>());
        var cached = new CachingArtifactReader(http, TimeProvider.System);
        var reference = new ArtefactRef(ArtefactKind.Agent, "helper", "v1");
        var reads = await Task.WhenAll(Enumerable.Range(0, 50).Select(async _ => await cached.FindAsync(new WorkspaceId("acme"), reference, Ct)));
        reads.Should().OnlyContain(a => a != null && a.Content.ToArray().SequenceEqual(plan));
        for (var i = 0; i < 20; i++)
        {
            await cached.FindAsync(new WorkspaceId("acme"), reference, Ct);
        }

        http.Requests.Should().Be(1, "a published version is read once in the process's life");

        await host.StopAsync(Ct);
        await host.DisposeAsync();
        (await cached.FindAsync(new WorkspaceId("acme"), reference, Ct))!.ContentHash.Should().Be(Convert.ToHexStringLower(SHA256.HashData(plan)),
            "a version read once keeps building while the design part is down");
        await FluentActions.Awaiting(async () => await cached.FindAsync(new WorkspaceId("acme"), new ArtefactRef(ArtefactKind.Agent, "helper", "v2"), Ct))
            .Should().ThrowAsync<Exception>("a version never read cannot be served while the design part is down, and is never taken for not found");
        http.Requests.Should().Be(2);
    }
}
