using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Artefacts;
using Prism.Studio.Infrastructure.Security;
using static Prism.Studio.Planes.Http.Tests.Rig;

namespace Prism.Studio.Planes.Http.Tests;

/// <summary>T12.3, L09, section 7: the HTTP reader of published artefacts against a recorded design part.</summary>
public sealed class HttpArtefactReaderTests
{
    private static readonly byte[] Plan = Encoding.UTF8.GetBytes("""{"schema":"prism.studio/agent/1"}""");
    private static readonly string Hash = Convert.ToHexStringLower(SHA256.HashData(Plan));
    private static readonly WorkspaceId Acme = new("acme");

    private static (HttpPublishedArtifactReader Reader, RecordedComponent Component) Make(Func<Received, HttpResponseMessage> answer)
    {
        var component = new RecordedComponent(answer);
        var reader = new HttpPublishedArtifactReader(new HttpArtefactReaderOptions { DesignPart = new Uri("http://design.test"), Subject = "runtime-1" },
            new HttpPlaneHandler(component), new NamedTokens());
        return (reader, component);
    }

    private static HttpResponseMessage Artefact(string? hash = null, string? expires = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Plan) };
        response.Headers.TryAddWithoutValidation("X-Content-Hash", hash ?? Hash);
        response.Headers.TryAddWithoutValidation("X-Schema", "prism.studio/agent/1");
        response.Headers.TryAddWithoutValidation("X-Artefact-Version", "v%201");
        response.Headers.TryAddWithoutValidation("X-Design-Version", "0195a1b2-0000-7000-8000-000000000001");
        if (expires is not null)
        {
            response.Headers.TryAddWithoutValidation("X-Expires-At", expires);
        }

        return response;
    }

    [Fact]
    public async Task An_artefact_is_read_by_its_exact_reference_with_a_token_of_the_runtime_host()
    {
        var (reader, component) = Make(_ => Artefact(expires: "2026-12-28T11:00:00Z"));
        using var owned = reader;
        var artefact = await reader.FindAsync(Acme, new ArtefactRef(ArtefactKind.Workflow, "flow", "3"), Ct);
        artefact!.Content.ToArray().Should().Equal(Plan);
        artefact.ContentHash.Should().Be(Hash);
        artefact.Schema.Should().Be("prism.studio/agent/1");
        artefact.Ref.Version.Should().Be("v 1");
        artefact.DesignVersion.Should().NotBeNull();
        artefact.ExpiresAt.Should().Be(DateTimeOffset.Parse("2026-12-28T11:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        component.Last.PathAndQuery.Should().Be("/api/v1/runtime/artefacts/acme/workflow/flow/3");
        component.Last.Headers["Authorization"].Should().Be("Bearer prism-studio:acme:runtime-1");
        reader.Requests.Should().Be(1);
    }

    [Fact]
    public async Task A_pinned_name_and_a_blob_are_read_and_none_is_null()
    {
        var blob = Encoding.UTF8.GetBytes("file");
        var blobHash = Convert.ToHexStringLower(SHA256.HashData(blob));
        var (reader, component) = Make(r => r.PathAndQuery switch
        {
            "/api/v1/runtime/artefacts/acme/agent/helper-pinned" => Artefact(),
            var p when p == $"/api/v1/runtime/blobs/acme/{blobHash}" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(blob) },
            _ => RecordedComponent.Status(HttpStatusCode.NotFound),
        });
        using var owned = reader;
        (await reader.FindOnlyVersionAsync(Acme, "helper-pinned", Ct))!.Ref.Kind.Should().Be(ArtefactKind.Agent);
        await using (var stream = await reader.OpenBlobAsync(Acme, blobHash, Ct))
        {
            stream.Should().NotBeNull();
        }

        (await reader.OpenBlobAsync(Acme, new string('0', 64), Ct)).Should().BeNull();
        (await reader.FindAsync(Acme, new ArtefactRef(ArtefactKind.Agent, "none", "1"), Ct)).Should().BeNull();
    }

    [Fact]
    public async Task Content_that_does_not_match_its_hash_is_never_handed_on()
    {
        var (reader, _) = Make(r => r.PathAndQuery.Contains("/blobs/", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([9]) }
            : Artefact(hash: new string('a', 64)));
        using var owned = reader;
        await FluentActions.Awaiting(async () => await reader.FindAsync(Acme, new ArtefactRef(ArtefactKind.Agent, "a", "1"), Ct)).Should().ThrowAsync<ArtefactStoreUnavailableException>();
        await FluentActions.Awaiting(async () => await reader.OpenBlobAsync(Acme, new string('b', 64), Ct)).Should().ThrowAsync<ArtefactStoreUnavailableException>();
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_design_part_that_cannot_answer_is_unavailable_never_not_found(HttpStatusCode status)
    {
        var (reader, _) = Make(_ => RecordedComponent.Status(status));
        using var owned = reader;
        await FluentActions.Awaiting(async () => await reader.FindAsync(Acme, new ArtefactRef(ArtefactKind.Agent, "a", "1"), Ct)).Should().ThrowAsync<ArtefactStoreUnavailableException>();
    }

    [Fact]
    public async Task A_design_part_that_is_down_or_slow_is_unavailable()
    {
        var (down, _) = Make(_ => throw new HttpRequestException("refused"));
        using var ownedDown = down;
        await FluentActions.Awaiting(async () => await down.FindOnlyVersionAsync(Acme, "x-pinned", Ct)).Should().ThrowAsync<ArtefactStoreUnavailableException>();

        var component = new RecordedComponent(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return RecordedComponent.Status(HttpStatusCode.OK);
        });
        using var slow = new HttpPublishedArtifactReader(new HttpArtefactReaderOptions { DesignPart = new Uri("http://design.test/"), Timeout = TimeSpan.FromMilliseconds(50) },
            new HttpPlaneHandler(component), new NamedTokens());
        await FluentActions.Awaiting(async () => await slow.FindAsync(Acme, new ArtefactRef(ArtefactKind.Agent, "a", "1"), Ct)).Should().ThrowAsync<ArtefactStoreUnavailableException>();

        using var unset = new HttpPublishedArtifactReader(new HttpArtefactReaderOptions(), new HttpPlaneHandler(component), new NamedTokens());
        await FluentActions.Awaiting(async () => await unset.FindAsync(Acme, new ArtefactRef(ArtefactKind.Agent, "a", "1"), Ct)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public void The_registrations_bind_each_plane_and_the_reader()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IServiceTokenSource>(new NamedTokens());
        services.AddSingleton<IAgentPlane>(Substitute.For<IAgentPlane>());
        services.AddPrismStudioHttpModelPlane(Options()).AddPrismStudioHttpAgentPlane(Options("agents-api")).AddPrismStudioHttpRunPlane(Options())
            .AddPrismStudioHttpArtefacts(new HttpArtefactReaderOptions { DesignPart = new Uri("http://design.test/") });
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IModelPlane>().Should().BeOfType<HttpModelPlane>();
        provider.GetRequiredService<IAgentPlane>().Should().BeOfType<HttpAgentPlane>();
        provider.GetRequiredService<IRunPlane>().Should().BeOfType<HttpRunPlane>();
        provider.GetRequiredService<HttpPublishedArtifactReader>().Should().NotBeNull();
        provider.GetRequiredService<HttpRunPlane>().Transport.Plane.Should().Be("run");
        provider.GetRequiredService<HttpModelPlane>().Transport.Options.Root.Should().Be(new Uri("http://component.test/"));
    }
}
