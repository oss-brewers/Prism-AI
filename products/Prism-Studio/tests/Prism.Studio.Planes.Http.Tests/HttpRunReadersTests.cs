using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Prism.Studio.Infrastructure.Security;
using static Prism.Studio.Planes.Http.Tests.Rig;

namespace Prism.Studio.Planes.Http.Tests;

/// <summary>T10.5, L09, section 7: a run's identity and passages read from and written to a recorded apps part's runtime routes, as a runtime host
/// that reads its artefacts over HTTP does.</summary>
public sealed class HttpRunReadersTests
{
    private static readonly WorkspaceId Acme = new("acme");
    private static readonly RunId Run = new("run_1");

    private static HttpRunReaderOptions Settings(TimeSpan? timeout = null) => new()
    {
        AppsPart = new Uri("http://apps.test"),
        Subject = "runtime-1",
        RetryDelay = TimeSpan.Zero,
        Timeout = timeout ?? TimeSpan.FromSeconds(5),
    };

    private static HttpRunIdentities Identities(RecordedComponent component, HttpRunReaderOptions? options = null, TimeProvider? time = null) =>
        new(options ?? Settings(), new HttpPlaneHandler(component), new NamedTokens(), time ?? TimeProvider.System);

    private static HttpRunPassages Passages(RecordedComponent component, HttpRunReaderOptions? options = null) =>
        new(options ?? Settings(), new HttpPlaneHandler(component), new NamedTokens(), TimeProvider.System);

    [Fact]
    public async Task A_persons_identity_is_read_with_their_groups_and_permissions_and_a_token_of_the_runtime_host()
    {
        var component = new RecordedComponent(_ => RecordedComponent.Json("""
            {"principal":{"subject":"user:ana","kind":"User","groups":["approvers","sales"],"permissions":["reader"]},"datasets":null}
            """));
        using var identities = Identities(component);
        var identity = await identities.FindAsync(Acme, Run, Ct);

        identity!.Principal.Workspace.Should().Be(Acme, "the workspace is the path's, never the answer's");
        identity.Principal.Subject.Should().Be("user:ana");
        identity.Principal.Kind.Should().Be(PrincipalKind.User);
        identity.Principal.Groups.Should().Equal("approvers", "sales");
        identity.Principal.Permissions.Should().BeEquivalentTo(["reader"]);
        identity.Datasets.Should().BeNull("Prism-RAG's grants alone decide what a person reads");
        component.Last.Method.Should().Be(HttpMethod.Get);
        component.Last.PathAndQuery.Should().Be("/api/v1/runtime/runs/acme/run_1/identity");
        component.Last.Headers["Authorization"].Should().Be("Bearer prism-studio:acme:runtime-1");
    }

    [Fact]
    public async Task An_apps_identity_carries_its_scope_and_is_kept_a_while_and_a_run_without_one_is_null()
    {
        var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-29T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var component = new RecordedComponent(r => r.PathAndQuery.Contains("/run_app/", StringComparison.Ordinal)
            ? RecordedComponent.Json("""{"principal":{"subject":"app:7","kind":"App","groups":[],"permissions":["dataset.read"]},"datasets":["ds-1","ds-2"]}""")
            : RecordedComponent.Status(HttpStatusCode.NoContent));
        using var identities = Identities(component, time: time);

        var app = await identities.FindAsync(Acme, new RunId("run_app"), Ct);
        app!.Principal.Kind.Should().Be(PrincipalKind.App);
        app.Datasets.Should().Equal("ds-1", "ds-2");
        (await identities.FindAsync(Acme, new RunId("run_app"), Ct)).Should().BeSameAs(app);
        identities.Requests.Should().Be(1, "a turn asks for the same run's identity several times");
        time.Advance(TimeSpan.FromMinutes(2));
        await identities.FindAsync(Acme, new RunId("run_app"), Ct);
        identities.Requests.Should().Be(2, "an identity kept a while is asked again, so that a change of groups is followed");

        (await identities.FindAsync(Acme, new RunId("run_none"), Ct)).Should().BeNull();
        (await identities.FindAsync(Acme, new RunId("run_none"), Ct)).Should().BeNull();
        identities.Requests.Should().Be(4, "no identity is never kept: the run's link may be written yet");
    }

    [Fact]
    public async Task Passages_are_written_and_read_in_order_of_number()
    {
        var component = new RecordedComponent(r => r.Method == HttpMethod.Post
            ? RecordedComponent.Status(HttpStatusCode.NoContent)
            : RecordedComponent.Json("""{"passages":[{"number":2,"binding":"main","chunk":"c2"},{"number":1,"binding":"main","chunk":"c1","ref":"h1"}]}"""));
        using var passages = Passages(component);

        await passages.AddAsync(Acme, Run, [new RunPassage(1, "main", "c1") { Ref = "h1" }, new RunPassage(2, "main", "c2")], Ct);
        component.Last.Method.Should().Be(HttpMethod.Post);
        component.Last.PathAndQuery.Should().Be("/api/v1/runtime/runs/acme/run_1/passages");
        component.Last.Headers["Authorization"].Should().Be("Bearer prism-studio:acme:runtime-1");
        var body = JsonElement.Parse(component.Last.Body!);
        body.GetProperty("passages").GetArrayLength().Should().Be(2);
        body.GetProperty("passages")[0].GetProperty("ref").GetString().Should().Be("h1");
        body.GetProperty("passages")[1].TryGetProperty("ref", out _).Should().BeFalse("a passage without a handle sends none");

        var read = await passages.ListAsync(Acme, Run, Ct);
        read.Should().Equal(new RunPassage(1, "main", "c1") { Ref = "h1" }, new RunPassage(2, "main", "c2"));
        component.Last.Method.Should().Be(HttpMethod.Get);

        var before = component.Requests.Count;
        await passages.AddAsync(Acme, Run, [], Ct);
        component.Requests.Count.Should().Be(before, "no passage sends nothing");
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task A_refusal_is_unavailable_at_once_never_no_identity(HttpStatusCode status)
    {
        var component = new RecordedComponent(_ => RecordedComponent.Status(status));
        using var identities = Identities(component);
        var refused = await FluentActions.Awaiting(async () => await identities.FindAsync(Acme, Run, Ct)).Should().ThrowAsync<PlaneException>();
        refused.Which.Error.Code.Should().Be(StudioErrors.PlaneUnavailable);
        component.Requests.Should().ContainSingle("a refusal is not mended by a retry");
        if (status == HttpStatusCode.NotFound)
        {
            refused.Which.Message.Should().Contain("not an apps part's address");
        }
    }

    [Fact]
    public async Task An_apps_part_that_fails_is_tried_again_then_unavailable()
    {
        var failing = new RecordedComponent(_ => RecordedComponent.Status(HttpStatusCode.ServiceUnavailable));
        using (var passages = Passages(failing))
        {
            (await FluentActions.Awaiting(async () => await passages.AddAsync(Acme, Run, [new RunPassage(1, "main", "c1")], Ct)).Should().ThrowAsync<PlaneException>())
                .Which.Error.Code.Should().Be(StudioErrors.PlaneUnavailable);
            failing.Requests.Count.Should().Be(3, "two retries after the first try");
        }

        var tries = 0;
        var mends = new RecordedComponent(_ => Interlocked.Increment(ref tries) == 1
            ? throw new HttpRequestException("refused")
            : RecordedComponent.Json("""{"passages":[]}"""));
        using (var passages = Passages(mends))
        {
            (await passages.ListAsync(Acme, Run, Ct)).Should().BeEmpty("a call that failed once is tried again");
        }

        var slow = new RecordedComponent(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return RecordedComponent.Status(HttpStatusCode.OK);
        });
        using (var identities = Identities(slow, Settings(TimeSpan.FromMilliseconds(50))))
        {
            await FluentActions.Awaiting(async () => await identities.FindAsync(Acme, Run, Ct)).Should().ThrowAsync<PlaneException>();
        }

        using var unset = new HttpRunIdentities(new HttpRunReaderOptions(), new HttpPlaneHandler(slow), new NamedTokens(), TimeProvider.System);
        await FluentActions.Awaiting(async () => await unset.FindAsync(Acme, Run, Ct)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task An_answer_that_cannot_be_read_is_unavailable()
    {
        var component = new RecordedComponent(r => r.PathAndQuery.EndsWith("/identity", StringComparison.Ordinal)
            ? RecordedComponent.Json("""{"principal":{"kind":"User"}}""")
            : RecordedComponent.Json("""{"passages":[{"number":1}]}"""));
        using var identities = Identities(component);
        using var passages = Passages(component);
        await FluentActions.Awaiting(async () => await identities.FindAsync(Acme, Run, Ct)).Should().ThrowAsync<PlaneException>();
        await FluentActions.Awaiting(async () => await passages.ListAsync(Acme, Run, Ct)).Should().ThrowAsync<PlaneException>();
    }

    [Fact]
    public void The_registration_replaces_the_hosts_identities_and_passages()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IServiceTokenSource>(new NamedTokens());
        services.AddSingleton(Substitute.For<IRunPassages>());
        services.AddPrismStudioHttpRunReaders(Settings());
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IRunIdentities>().Should().BeOfType<HttpRunIdentities>();
        provider.GetRequiredService<IRunPassages>().Should().BeOfType<HttpRunPassages>();
        provider.GetServices<IRunPassages>().Should().ContainSingle();
    }
}
