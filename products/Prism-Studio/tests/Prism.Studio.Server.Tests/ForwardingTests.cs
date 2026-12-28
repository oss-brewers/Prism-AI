using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Catalogue.Context;
using Prism.Studio.Planes;
using Prism.Studio.Plans;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T10.1: the forwarding route <c>/workspaces/{workspace}/context/{binding}/{**path}</c> (L06, section 7.2): a path off the allow-list of
/// Prism-RAG's description is 404 and an administration route is never reachable; a person without the permission is refused before any call; a header
/// not on the list is dropped, both ways; a server-sent stream arrives event by event.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed class ForwardingTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(ServerRig Rig, ForwardingPlane Plane)> RigAsync(PostgreSqlFixture postgres)
    {
        var plane = new ForwardingPlane();
        var rig = await ServerRig.CreateAsync(postgres, configure: s => s.AddSingleton<IContextPlane>(plane));
        (await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin, new { id = "main", name = "Main", mode = "inprocess" })).Response.EnsureSuccessStatusCode();
        return (rig, plane);
    }

    [Theory]
    [InlineData("GET", "/rag/v1/nowhere")]
    [InlineData("GET", "/rag/v1/admin/tenants/acme")]
    [InlineData("POST", "/rag/v1/admin/tenants/acme:erase")]
    [InlineData("GET", "/rag/v1/admin/status")]
    [InlineData("POST", "/rag/v1/api-keys")]
    [InlineData("GET", "/rag/v1/webhook-subscriptions")]
    [InlineData("PUT", "/rag/v1/grants")]
    [InlineData("GET", "/rag/v1/system/info")]
    [InlineData("DELETE", "/rag/v1/datasets")]
    [InlineData("GET", "/rag/v1/datasets/ds/../../admin/status")]
    [InlineData("GET", "/openapi/v1.json")]
    public async Task A_path_off_the_allow_list_or_an_administration_route_is_404_with_no_call(string method, string path)
    {
        var (rig, plane) = await RigAsync(postgres);
        await using var _ = rig;
        var (response, body) = await rig.SendAsync(new HttpMethod(method), "context/main" + path, ServerRig.Admin);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound, body.ToString());
        plane.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task The_allow_list_is_made_from_prism_rags_description_without_its_administration_routes()
    {
        ContextRoutes.DescriptionVersion.Should().Be("1.0.0");
        ContextRoutes.Allowed.Should().HaveCountGreaterThan(150);
        ContextRoutes.Allowed.Should().NotContain(r => r.Template.StartsWith("/rag/v1/admin/", StringComparison.Ordinal) || r.Tag == "Administration" || r.Tag == "API keys");
        ContextRoutes.Match("GET", "/rag/v1/datasets/ds_1/documents").Should().NotBeNull();
        ContextRoutes.Match("POST", "/rag/v1/templates:validate")!.Template.Should().Be("/rag/v1/templates:validate");
        ContextRoutes.Match("GET", "/rag/v1/templates/ingestion/builtin/general").Should().NotBeNull();
        ContextRoutes.Match("POST", "/rag/v1/datasets/ds_1:apply-profile")!.Template.Should().Be("/rag/v1/datasets/{datasetId}:apply-profile");
        ContextRoutes.Match("HEAD", "/rag/v1/datasets").Should().NotBeNull("a HEAD is a GET's");
        ContextRoutes.Match("GET", "/rag/v1/datasets/ds_1/documents/doc_1/extra/more").Should().BeNull();
        ContextRoutes.Match("GET", "/rag/v1//datasets").Should().BeNull();
    }

    [Fact]
    public async Task A_person_without_the_permission_is_refused_before_any_call()
    {
        var (rig, plane) = await RigAsync(postgres);
        await using var _ = rig;

        (await rig.SendAsync(HttpMethod.Post, "context/main/rag/v1/datasets", ServerRig.Viewer, new { name = "x" })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Get, "context/main/rag/v1/datasets", ServerRig.Key)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "a key is not a person");
        (await rig.SendAsync(HttpMethod.Get, "context/main/rag/v1/datasets", ServerRig.OtherKey)).Response.StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await rig.SendAsync(HttpMethod.Get, "context/other/rag/v1/datasets", ServerRig.Viewer)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, "not a binding of the workspace");
        plane.Requests.Should().BeEmpty();

        (await rig.SendAsync(HttpMethod.Get, "context/main/rag/v1/datasets", ServerRig.Viewer)).Response.StatusCode.Should().Be(HttpStatusCode.OK, "a member reads");
        (await rig.SendAsync(HttpMethod.Post, "context/main/rag/v1/datasets", ServerRig.Builder, new { name = "x" })).Response.StatusCode.Should().Be(HttpStatusCode.OK, "a builder changes");
        plane.Requests.Select(r => (r.Method, r.Path, r.By)).Should().Equal(("GET", "/rag/v1/datasets", "user:vic"), ("POST", "/rag/v1/datasets", "user:ana"));
    }

    [Fact]
    public async Task Only_the_listed_headers_pass_either_way_and_the_body_and_status_are_unchanged()
    {
        var (rig, plane) = await RigAsync(postgres);
        await using var _ = rig;
        plane.Respond = _ => new ForwardedResponse(201)
        {
            Headers = [new("Content-Type", "application/json"), new("ETag", "\"v2\""), new("Set-Cookie", "rag=1"), new("X-Internal-Trace", "secret"), new("Server", "kestrel")],
            Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"id\":\"ds_9\"}")),
        };
        var request = rig.Request(HttpMethod.Post, "context/main/rag/v1/datasets?dryRun=true", ServerRig.Builder, new { name = "contracts" });
        request.Headers.TryAddWithoutValidation("If-Match", "\"v1\"");
        request.Headers.TryAddWithoutValidation("Idempotency-Key", "k-1");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "10.0.0.1");
        request.Headers.TryAddWithoutValidation("Cookie", "prism_session=abc");
        var response = await rig.Client.SendAsync(request, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Be("{\"id\":\"ds_9\"}");
        response.Headers.ETag!.Tag.Should().Be("\"v2\"");
        response.Headers.Contains("Set-Cookie").Should().BeFalse();
        response.Headers.Contains("X-Internal-Trace").Should().BeFalse();

        var sent = plane.Requests.Single();
        sent.Query.Should().Be("?dryRun=true");
        sent.Body.Should().Contain("contracts");
        sent.Headers.Select(h => h.Key).Should().BeEquivalentTo(["Content-Type", "If-Match", "Idempotency-Key"]);
        sent.Headers.Should().NotContain(h => h.Key == "Authorization" || h.Key == "Cookie" || h.Key == "X-Forwarded-For");
    }

    [Fact]
    public async Task A_server_sent_stream_arrives_event_by_event()
    {
        var (rig, plane) = await RigAsync(postgres);
        await using var _ = rig;
        var pipe = new Pipe();
        plane.Respond = _ => new ForwardedResponse(200) { Headers = [new("Content-Type", "text/event-stream")], Body = pipe.Reader.AsStream() };
        var request = rig.Request(HttpMethod.Get, "context/main/rag/v1/datasets/ds/events", ServerRig.Viewer);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.TryAddWithoutValidation("Last-Event-ID", "4");
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("id: 5\ndata: {\"progress\":5}\n\n"), Ct);

        using var response = await rig.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        (await reader.ReadLineAsync(limit.Token)).Should().Be("id: 5", "the first event arrives while the stream is still open");
        (await reader.ReadLineAsync(limit.Token)).Should().Be("data: {\"progress\":5}");
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("id: 6\ndata: {\"progress\":6}\n\n"), Ct);
        (await reader.ReadLineAsync(limit.Token)).Should().BeEmpty();
        (await reader.ReadLineAsync(limit.Token)).Should().Be("id: 6");
        await pipe.Writer.CompleteAsync();
        plane.Requests.Single().Headers.Should().Contain(new KeyValuePair<string, string>("Last-Event-ID", "4"));
    }

    /// <summary>A context plane that records what it is asked to forward and answers what the test says.</summary>
    internal sealed class ForwardingPlane : IContextPlane
    {
        public sealed record Forwarded(string Method, string Path, string? Query, IReadOnlyList<KeyValuePair<string, string>> Headers, string Body, string By);

        public ConcurrentQueue<Forwarded> Requests { get; } = new();

        public Func<ForwardedRequest, ForwardedResponse> Respond { get; set; } = _ => new ForwardedResponse(200)
        {
            Headers = [new("Content-Type", "application/json")],
            Body = new MemoryStream("{\"items\":[]}"u8.ToArray()),
        };

        public string Component => "prism-rag";

        public bool IsAvailable => true;

        public ValueTask<PlaneHealth> CheckAsync(CancellationToken ct) => ValueTask.FromResult(new PlaneHealth(true, "1.0.0", true));

        public IReadOnlyList<string> Bindings(WorkspaceId workspace) => ["main"];

        public ValueTask<PlaneHealth> CheckBindingAsync(Principal by, string binding, CancellationToken ct) => CheckAsync(ct);

        public async ValueTask<ForwardedResponse> ForwardAsync(Principal by, string binding, ForwardedRequest request, CancellationToken ct)
        {
            var body = request.Body is null ? string.Empty : await new StreamReader(request.Body).ReadToEndAsync(ct);
            Requests.Enqueue(new Forwarded(request.Method, request.Path, request.Query, request.Headers, body, by.Subject));
            return Respond(request);
        }

        public ValueTask<ContextCatalogue> GetCatalogueAsync(Principal by, string binding, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<IReadOnlyList<Finding>> ValidateTemplatesAsync(Principal by, string binding, IReadOnlyList<TemplateDocument> templates, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<TemplateTestResult> TestTemplateAsync(Principal by, string binding, TemplateTestRequest request, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<ContextPublication> PublishAsync(Principal by, string binding, ContextPlan plan, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<IReadOnlyList<DatasetActivation>> PreviewActivationAsync(Principal by, string binding, IReadOnlyList<DatasetPin> pins, CancellationToken ct) =>
            throw new NotSupportedException();

        public ValueTask<IReadOnlyList<DatasetActivation>> ActivateAsync(Principal by, string binding, IReadOnlyList<DatasetPin> pins, ReapplyMode reapply, CancellationToken ct) =>
            throw new NotSupportedException();

        public ValueTask<CitationResult> AttributeCitationsAsync(Principal by, string binding, CitationRequest request, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask EnsureTenantAsync(Principal by, string binding, ContextLimits limits, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask<ErasureReport> EraseTenantAsync(Principal by, string binding, CancellationToken ct) => ValueTask.FromResult(new ErasureReport(Component));

        public ValueTask<ErasureReport> ForgetUserAsync(Principal by, string binding, string subject, CancellationToken ct) => ValueTask.FromResult(new ErasureReport(Component));
    }
}
