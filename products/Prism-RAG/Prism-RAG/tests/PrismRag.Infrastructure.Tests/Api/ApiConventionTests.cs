using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Operations;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Infrastructure.Tests.Persistence;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Infrastructure.Tests.Api;

/// <summary>A test host with the API conventions and the routes a test maps, signed in by a header.</summary>
internal static class ConventionHost
{
    public const string UserHeader = "X-Test-User";

    public static async Task<WebApplication> StartAsync(Action<WebApplication> map, Action<IServiceCollection>? services = null, string? database = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.WebHost.UseTestServer();
        if (database is not null)
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:prismrag"] = database });

            // The test database is built from the model by its owner, without the application role.
            builder.Services.AddSingleton(new PersistenceOptions { ConnectionString = database, ApplicationRole = string.Empty });
            builder.Services.AddPrismRagPersistence(builder.Configuration, checkSchemaVersion: false);
        }

        builder.Services.AddProblemDetails();
        builder.Services.AddPrismRagTenancy();
        builder.Services.AddPrismRagApiConventions();
        builder.Services.ConfigureHttpJsonOptions(json => json.SerializerOptions.UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow);
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, HeaderUser>("test", null);
        builder.Services.AddAuthorization();
        services?.Invoke(builder.Services);
        var app = builder.Build();
        app.UseAuthentication();
        app.UsePrismRagRequestLimits();
        app.UseAuthorization();
        map(app);
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    public static async Task<string?> CodeOfAsync(HttpResponseMessage response) =>
        JsonElement.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).GetProperty("code").GetString();

    /// <summary>Signs the request in as the user its header names, if any.</summary>
    private sealed class HeaderUser(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(Request.Headers[UserHeader].ToString() is { Length: > 0 } user
                ? AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim(PrismRagClaimTypes.Subject, user)], "test")), "test"))
                : AuthenticateResult.NoResult());
    }
}

internal sealed record Thing(string Name, int Size);

internal sealed class ThingValidator : AbstractValidator<Thing>
{
    public ThingValidator()
    {
        RuleFor(thing => thing.Name).NotEmpty().WithMessage("Name the thing.");
        RuleFor(thing => thing.Size).InclusiveBetween(1, 10).WithMessage("The size is 1 to 10.");
    }
}

[Trait("Category", "Unit")]
public sealed class ProblemDetailsMapperTests
{
    [Theory]
    [InlineData(ErrorKind.Validation, 400)]
    [InlineData(ErrorKind.Unauthenticated, 401)]
    [InlineData(ErrorKind.Forbidden, 403)]
    [InlineData(ErrorKind.NotFound, 404)]
    [InlineData(ErrorKind.Conflict, 409)]
    [InlineData(ErrorKind.PreconditionFailed, 412)]
    [InlineData(ErrorKind.PayloadTooLarge, 413)]
    public void Error__of_each_kind__maps_to_its_status_with_its_code(ErrorKind kind, int status)
    {
        var problem = ProblemMapping.ToProblemDetails(new Error("thing.code", kind, "The message."));

        problem.Status.Should().Be(status);
        problem.Extensions[ProblemMapping.CodeExtension].Should().Be("thing.code");
        problem.Detail.Should().Be("The message.");
        problem.Title.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Validation_error__groups_its_failures_by_field()
    {
        var problem = ProblemMapping.ToProblemDetails(new ValidationError([new("name", "Name it."), new("name", "Shorter."), new("size", "Bigger.")]));

        problem.Status.Should().Be(400);
        problem.Extensions["errors"].Should().BeEquivalentTo(new Dictionary<string, string[]> { ["name"] = ["Name it.", "Shorter."], ["size"] = ["Bigger."] });
    }

    [Fact]
    public void Codes__of_the_product__are_catalogued_for_the_api_description() =>
        ErrorCodeCatalog.All().Should().Contain([PermissionErrorCodes.Forbidden, ApiErrorCodes.IdempotencyKeyReused, ApiErrorCodes.RateLimitExceeded]).And.OnlyHaveUniqueItems();
}

[Trait("Category", "Component")]
public sealed class ValidationFilterTests
{
    [Fact]
    public async Task Invalid_body__is_a_400_with_its_failures_by_field__and_a_valid_one_runs()
    {
        await using var app = await ConventionHost.StartAsync(
            routes => routes.MapPost("/api/v1/things", (Thing thing) => Results.Ok(thing)).WithValidation<RouteHandlerBuilder, Thing>(),
            services => services.AddSingleton<IValidator<Thing>, ThingValidator>());

        var invalid = await app.GetTestClient().PostAsJsonAsync("/api/v1/things", new Thing("", 99), TestContext.Current.CancellationToken);
        var valid = await app.GetTestClient().PostAsJsonAsync("/api/v1/things", new Thing("box", 3), TestContext.Current.CancellationToken);

        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        JsonElement.Parse(await invalid.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).GetProperty("errors").EnumerateObject().Select(field => field.Name).Should().BeEquivalentTo(["name", "size"]);
        valid.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Body_with_an_unknown_property__is_refused()
    {
        await using var app = await ConventionHost.StartAsync(routes => routes.MapPost("/api/v1/things", (Thing thing) => Results.Ok(thing)));

        using var content = new StringContent("{\"name\":\"box\",\"size\":3,\"colour\":\"red\"}", Encoding.UTF8, "application/json");
        var response = await app.GetTestClient().PostAsync(new Uri("/api/v1/things", UriKind.Relative), content, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}

[Trait("Category", "Component")]
public sealed class ETagTests
{
    private uint _version = 7;

    [Fact]
    public async Task Get__returns_the_entity_tag__a_matching_change_succeeds__a_stale_one_is_412__none_is_428()
    {
        await using var app = await ConventionHost.StartAsync(routes =>
        {
            routes.MapGet("/api/v1/config", (HttpContext context) =>
            {
                EntityTags.Set(context.Response, _version);
                return Results.Ok();
            });
            routes.MapPut("/api/v1/config", (HttpContext context) =>
            {
                var check = EntityTags.Check(context.Request, _version);
                if (check.IsFailure)
                {
                    return check.Error.ToProblem();
                }

                _version++;
                return Results.NoContent();
            }).RequireIfMatch();
        });
        var client = app.GetTestClient();

        var read = await client.GetAsync(new Uri("/api/v1/config", UriKind.Relative), TestContext.Current.CancellationToken);
        var tag = read.Headers.ETag!.Tag;
        var matching = await PutAsync(client, tag);
        var stale = await PutAsync(client, tag);
        var none = await PutAsync(client, null);
        var malformed = await PutAsync(client, "W/\"x\"");

        tag.Should().Be(EntityTags.Of(7));
        matching.StatusCode.Should().Be(HttpStatusCode.NoContent);
        stale.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        (await ConventionHost.CodeOfAsync(stale)).Should().Be(EntityTags.Stale);
        none.StatusCode.Should().Be((HttpStatusCode)428);
        (await ConventionHost.CodeOfAsync(none)).Should().Be(EntityTags.PreconditionRequired);
        malformed.StatusCode.Should().Be((HttpStatusCode)428);
    }

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, string? tag)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1/config");
        if (tag is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", tag);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}

[Trait("Category", "Component")]
public sealed class CursorPaginationTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Pages__cover_every_item_once__even_with_items_inserted_while_paging()
    {
        var ids = new IdFactory(TimeProvider.System);
        var items = Enumerable.Range(0, 25).Select(_ => ids.NewGuid()).ToList();
        var page = new PageRequest(10, null, [], new Dictionary<string, string>(), IncludeTotal: true);
        var seen = new List<Guid>();
        long? total = null;
        while (true)
        {
            var result = await Cursors.PageAsync(items.AsQueryable(), id => id, page, (query, _) => Task.FromResult(query.ToList()), Cancellation);
            total ??= result.Total;
            seen.AddRange(result.Items);
            items.Add(ids.NewGuid());
            if (result.NextCursor is null)
            {
                total.Should().Be(25);
                result.Total.Should().BeNull("the total was asked for on the first page only");
                break;
            }

            page = page with { Cursor = result.NextCursor, IncludeTotal = false };
        }

        seen.Should().OnlyHaveUniqueItems();
        seen.Should().Contain(items.Take(25));
        seen.Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task Binding__reads_limit_cursor_sort_filters_and_total__and_caps_the_limit()
    {
        PageRequest? bound = null;
        await using var app = await ConventionHost.StartAsync(routes => routes.MapGet("/api/v1/list", (PageRequest page) =>
        {
            bound = page;
            return Results.Ok();
        }));
        var cursor = Cursors.Encode(Guid.Empty.ToString());

        var response = await app.GetTestClient().GetAsync(new Uri($"/api/v1/list?limit=500&cursor={cursor}&sort=-createdAt,name&filter[status]=ready&includeTotal=true", UriKind.Relative), Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        bound.Should().BeEquivalentTo(new PageRequest(PageRequest.MaximumLimit, cursor, [new SortField("createdAt", true), new SortField("name", false)], new Dictionary<string, string> { ["status"] = "ready" }, IncludeTotal: true));
    }

    [Theory]
    [InlineData("limit=0")]
    [InlineData("limit=ten")]
    [InlineData("cursor=not-ours")]
    public async Task Binding__a_malformed_parameter__is_a_400(string query)
    {
        await using var app = await ConventionHost.StartAsync(routes => routes.MapGet("/api/v1/list", (PageRequest page) => Results.Ok()));

        var response = await app.GetTestClient().GetAsync(new Uri($"/api/v1/list?{query}", UriKind.Relative), Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public void Cursor__round_trips__and_refuses_what_it_did_not_make()
    {
        Cursors.Decode(Cursors.Encode("abc")).Should().Be("abc");
        Cursors.Decode("!!!").Should().BeNull();
        Cursors.Decode(Convert.ToBase64String(Encoding.UTF8.GetBytes("x:abc"))).Should().BeNull();
    }
}

[Trait("Category", "Component")]
public sealed class RateLimitingTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Exceeding_the_limit__is_a_429_with_retry_after__per_partition__and_a_change_of_setting_applies_at_once()
    {
        var settings = new MemorySettings();
        await settings.SetAsync(ApiSettings.ManagementPerMinute, 2, null, Cancellation);
        await using var app = await ConventionHost.StartAsync(routes => routes.MapGet("/api/v1/thing", () => Results.Ok()), services => services.AddSingleton<ISettings>(settings));
        var client = app.GetTestClient();

        var first = await GetAsync(client, "alice");
        var second = await GetAsync(client, "alice");
        var third = await GetAsync(client, "alice");
        var other = await GetAsync(client, "bob");
        await settings.SetAsync(ApiSettings.ManagementPerMinute, 5, null, Cancellation);
        var raised = await GetAsync(client, "alice");

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        third.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        third.Headers.RetryAfter.Should().NotBeNull();
        (await ConventionHost.CodeOfAsync(third)).Should().Be(RateLimitingMiddleware.Code);
        other.StatusCode.Should().Be(HttpStatusCode.OK, "another credential has a partition of its own");
        raised.StatusCode.Should().Be(HttpStatusCode.OK, "the new limit starts a new window");
    }

    [Fact]
    public async Task Authentication_routes__are_limited_per_client_address__and_routes_outside_the_api_not_at_all()
    {
        var settings = new MemorySettings();
        await settings.SetAsync(ApiSettings.AuthenticationPerMinute, 1, null, Cancellation);
        await using var app = await ConventionHost.StartAsync(
            routes =>
            {
                // A route outside the management class declares its class; none is inferred from its path.
                routes.MapPost("/rag/v1/sign-in", () => Results.NoContent()).InClass(EndpointClass.Authentication);
                routes.MapGet("/health", () => Results.Ok());
                routes.MapGet("/api/v1/public/thing", () => Results.Ok()).InClass(EndpointClass.PublicEmbed);
            },
            services => services.AddSingleton<ISettings>(settings));
        var client = app.GetTestClient();

        var first = await client.PostAsync(new Uri("/rag/v1/sign-in", UriKind.Relative), null, Cancellation);
        var second = await client.PostAsync(new Uri("/rag/v1/sign-in", UriKind.Relative), null, Cancellation);
        var health = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => client.GetAsync(new Uri("/health", UriKind.Relative), Cancellation)));
        var embed = await client.GetAsync(new Uri("/api/v1/public/thing", UriKind.Relative), Cancellation);

        first.StatusCode.Should().Be(HttpStatusCode.NoContent);
        second.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        health.Should().OnlyContain(response => response.StatusCode == HttpStatusCode.OK);
        embed.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Body_over_the_limit__is_a_413_before_it_is_read()
    {
        var settings = new MemorySettings();
        await settings.SetAsync(ApiSettings.ManagementBodyLimit, 2048L, null, Cancellation);
        await using var app = await ConventionHost.StartAsync(routes => routes.MapPost("/api/v1/thing", () => Results.NoContent()), services => services.AddSingleton<ISettings>(settings));

        using var large = new ByteArrayContent(new byte[4096]);
        using var small = new ByteArrayContent(new byte[16]);
        var refused = await app.GetTestClient().PostAsync(new Uri("/api/v1/thing", UriKind.Relative), large, Cancellation);
        var admitted = await app.GetTestClient().PostAsync(new Uri("/api/v1/thing", UriKind.Relative), small, Cancellation);

        refused.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await ConventionHost.CodeOfAsync(refused)).Should().Be(RequestLimitsMiddleware.Code);
        admitted.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Without_settings__the_defaults_apply()
    {
        await using var app = await ConventionHost.StartAsync(routes => routes.MapGet("/api/v1/thing", () => Results.Ok()));

        (await GetAsync(app.GetTestClient(), "alice")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string user)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/thing");
        request.Headers.Add(ConventionHost.UserHeader, TestSubjects.New().ToString().Length > 0 ? user : user);
        return await client.SendAsync(request, Cancellation);
    }

    /// <summary>Settings in memory, as a host without the Platform module would have them.</summary>
    private sealed class MemorySettings : ISettings
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);

        public Task<T> GetAsync<T>(SettingKey<T> key, TenantId? workspace, CancellationToken cancellationToken) =>
            Task.FromResult(_values.TryGetValue(key.Name, out var value) ? (T)value! : key.Default);

        public Task<Result> SetAsync<T>(SettingKey<T> key, T value, TenantId? workspace, CancellationToken cancellationToken)
        {
            _values[key.Name] = value;
            return Task.FromResult(Result.Success());
        }
    }
}

[Trait("Category", "Component")]
public sealed class EventStreamTests
{
    [Fact]
    public async Task Stream__writes_each_event__beats_while_quiet__and_hands_over_the_last_event_id()
    {
        string? lastEventId = null;
        await using var app = await ConventionHost.StartAsync(routes => routes.MapGet("/api/v1/events", async (HttpContext context) =>
        {
            lastEventId = EventStreams.LastEventId(context.Request);
            await EventStreams.WriteAsync(context, EventsAsync(), TimeSpan.FromMilliseconds(50), context.RequestAborted);
        }));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        request.Headers.Add("Last-Event-ID", "41");

        var response = await app.GetTestClient().SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        lastEventId.Should().Be("41");
        body.Should().Contain("id: 42\nevent: progress\ndata: {\"percent\":50}\n\n").And.Contain(": heartbeat\n\n").And.Contain("id: 43\nevent: done\ndata: line one\ndata: line two\n\n");
    }

    private static async IAsyncEnumerable<ServerSentEvent> EventsAsync()
    {
        yield return new ServerSentEvent("42", "progress", "{\"percent\":50}");
        await Task.Delay(200);
        yield return new ServerSentEvent("43", "done", "line one\nline two");
    }
}

[Trait("Category", "Component")]
[Collection(PersistenceDatabaseCollection.Name)]
public sealed class IdempotencyFilterTests(PostgresFixture server) : IAsyncLifetime
{
    private int _runs;
    private string _database = string.Empty;
    private readonly SemaphoreSlim _gate = new(0);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _database = await TestDatabases.CreateAsync(server);
    }

    public ValueTask DisposeAsync()
    {
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Repeat__with_the_same_key_and_body__returns_the_stored_answer_without_running_again()
    {
        await using var app = await StartAsync();

        var first = await PostAsync(app, "key-1", new Thing("box", 3));
        var repeat = await PostAsync(app, "key-1", new Thing("box", 3));

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        repeat.StatusCode.Should().Be(HttpStatusCode.Created);
        repeat.Headers.Location.Should().Be(first.Headers.Location);
        repeat.Headers.GetValues("Idempotent-Replayed").Should().Equal("true");
        (await repeat.Content.ReadFromJsonAsync<Created>(Cancellation)).Should().Be(await first.Content.ReadFromJsonAsync<Created>(Cancellation));
        _runs.Should().Be(1);
    }

    [Fact]
    public async Task Same_key__with_another_body__is_a_422()
    {
        await using var app = await StartAsync();

        await PostAsync(app, "key-2", new Thing("box", 3));
        var other = await PostAsync(app, "key-2", new Thing("crate", 3));

        other.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await ConventionHost.CodeOfAsync(other)).Should().Be(IdempotencyEndpointFilter.MismatchCode);
        _runs.Should().Be(1);
    }

    [Fact]
    public async Task No_key__runs_every_time__and_a_failed_request_gives_its_key_back()
    {
        await using var app = await StartAsync();

        await PostAsync(app, null, new Thing("box", 3));
        await PostAsync(app, null, new Thing("box", 3));
        var failed = await PostAsync(app, "key-3", new Thing("fail", 3));
        var retried = await PostAsync(app, "key-3", new Thing("fail", 3));
        var tooLong = await PostAsync(app, new string('k', 201), new Thing("box", 3));

        _runs.Should().Be(4);
        failed.StatusCode.Should().Be(HttpStatusCode.Conflict);
        retried.StatusCode.Should().Be(HttpStatusCode.Conflict, "the key was given back, so the request ran again");
        tooLong.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Concurrent_duplicates__run_once()
    {
        await using var app = await StartAsync(blocking: true);

#pragma warning disable CA2025 // The first request is awaited below, before the host is disposed.
        var first = PostAsync(app, "key-4", new Thing("box", 3));
#pragma warning restore CA2025
        await Eventually.BecomesTrueAsync(() => Volatile.Read(ref _runs) == 1, "the first request to run", cancellationToken: Cancellation);
        var second = await PostAsync(app, "key-4", new Thing("box", 3));
        _gate.Release();

        (await first).StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ConventionHost.CodeOfAsync(second)).Should().Be(IdempotencyEndpointFilter.InProgressCode);
        _runs.Should().Be(1);
    }

    private Task<WebApplication> StartAsync(bool blocking = false) =>
        ConventionHost.StartAsync(
            routes => routes.MapPost("/api/v1/things", async (Thing thing) =>
            {
                Interlocked.Increment(ref _runs);
                if (blocking)
                {
                    await _gate.WaitAsync(Cancellation);
                }

                return thing.Name == "fail"
                    ? Error.Conflict("thing.failed", "It failed.").ToProblem()
                    : TypedResults.Created($"/api/v1/things/{thing.Name}", new Created(thing.Name, IdFactory.System.NewGuid()));
            }).WithIdempotency(),
            database: _database);

    private static async Task<HttpResponseMessage> PostAsync(WebApplication app, string? key, Thing thing)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/things") { Content = JsonContent.Create(thing) };
        request.Headers.Add(ConventionHost.UserHeader, "user-1");
        if (key is not null)
        {
            request.Headers.Add(IdempotencyEndpointFilter.Header, key);
        }

        return await app.GetTestClient().SendAsync(request, Cancellation);
    }

    internal sealed record Created(string Name, Guid Id);
}
