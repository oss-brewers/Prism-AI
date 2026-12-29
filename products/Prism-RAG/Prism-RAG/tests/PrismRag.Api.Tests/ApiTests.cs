using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using PrismRag.Abstractions.Operations;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Localization;
using PrismRag.Infrastructure.Plugins;
using PrismRag.SharedKernel;
using PrismRag.Testing.Plugins;

namespace PrismRag.Api.Tests;

/// <summary>Builds the API host the way <c>Program</c> does, on a test server, and lets a test add endpoints of its own.</summary>
internal static class TestApi
{
    public static async Task<WebApplication> StartAsync(Action<WebApplication>? map = null, bool withPlugins = true, string? webRoot = null, params KeyValuePair<string, string?>[] settings)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test", WebRootPath = webRoot });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(withPlugins ? InMemoryPlugin.Settings : []);
        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddPrismRagApi(withPlugins ? PluginCatalog.FromAssemblies(typeof(InMemoryPlugin).Assembly) : PluginCatalog.Empty);

        var app = builder.Build();
        map?.Invoke(app);
        app.UsePrismRagApi();
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }
}

[Trait("Category", "Component")]
public sealed class ProblemDetailsTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(ErrorKind.Validation, 400)]
    [InlineData(ErrorKind.Unauthenticated, 401)]
    [InlineData(ErrorKind.Forbidden, 403)]
    [InlineData(ErrorKind.NotFound, 404)]
    [InlineData(ErrorKind.Conflict, 409)]
    [InlineData(ErrorKind.PreconditionFailed, 412)]
    [InlineData(ErrorKind.PayloadTooLarge, 413)]
    [InlineData(ErrorKind.Unprocessable, 422)]
    [InlineData(ErrorKind.RateLimited, 429)]
    [InlineData(ErrorKind.NotImplemented, 501)]
    [InlineData(ErrorKind.Gone, 410)]
    [InlineData(ErrorKind.DependencyFailed, 503)]
    [InlineData(ErrorKind.Unexpected, 500)]
    public void StatusCodeOf__each_kind_of_error__maps_to_its_status(ErrorKind kind, int expected)
    {
        var problem = ProblemMapping.ToProblemDetails(new Error("test.code", kind, "A message."));

        problem.Status.Should().Be(expected);
        problem.Title.Should().NotBeNullOrEmpty();
        Enum.GetValues<ErrorKind>().Should().HaveCount(13, "a new kind of error needs a status of its own and a row in this test");
    }

    [Fact]
    public void StatusCodeOf__a_dependency_that_timed_out__is_a_gateway_timeout()
    {
        ProblemMapping.StatusCodeOf(Error.DependencyFailed("model.timeout", "The model did not answer in time.")).Should().Be(504);
        ProblemMapping.StatusCodeOf(Error.DependencyFailed("model.unavailable", "The model is down.")).Should().Be(503);
    }

    [Fact]
    public void ToProblemDetails__an_expected_error__carries_its_code_and_message()
    {
        var problem = ProblemMapping.ToProblemDetails(Error.Conflict("dataset.name_taken", "A dataset with this name exists."));

        problem.Detail.Should().Be("A dataset with this name exists.");
        problem.Extensions[ProblemMapping.CodeExtension].Should().Be("dataset.name_taken");
        problem.Extensions.Should().NotContainKey(ProblemMapping.ErrorsExtension);
    }

    [Fact]
    public void ToProblemDetails__a_validation_error__lists_the_fields()
    {
        var error = new ValidationError([new("name", "A name is required."), new("name", "A name has at most 64 characters."), new("chunkSize", "The size must be positive.")]);

        var problem = ProblemMapping.ToProblemDetails(error);

        problem.Status.Should().Be(400);
        problem.Extensions[ProblemMapping.CodeExtension].Should().Be("validation.failed");
        var errors = problem.Extensions[ProblemMapping.ErrorsExtension].Should().BeAssignableTo<IReadOnlyDictionary<string, IReadOnlyList<string>>>().Subject;
        errors["name"].Should().HaveCount(2);
        errors["chunkSize"].Should().Equal("The size must be positive.");
    }

    [Fact]
    public void ToProblemDetails__an_unexpected_error__hides_its_detail_and_its_code()
    {
        var problem = ProblemMapping.ToProblemDetails(Error.Unexpected("storage.disk_corrupt", "Sector 7 of /dev/sda1 is unreadable."));

        problem.Status.Should().Be(500);
        problem.Detail.Should().Be(ProblemMapping.UnexpectedDetail).And.NotContain("sda1");
        problem.Extensions[ProblemMapping.CodeExtension].Should().Be("internal.error");
    }

    [Fact]
    public async Task Http__an_error_returned_by_an_endpoint__is_a_problem_document_with_a_trace_id()
    {
        await using var app = await TestApi.StartAsync(app => app.MapGet("/test/missing", () => Error.NotFound("dataset.not_found", "There is no such dataset.").ToProblem()));

        var response = await app.GetTestClient().GetAsync(new Uri("/test/missing", UriKind.Relative), Cancellation);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        problem.GetProperty("status").GetInt32().Should().Be(404);
        problem.GetProperty("detail").GetString().Should().Be("There is no such dataset.");
        problem.GetProperty("code").GetString().Should().Be("dataset.not_found");
        problem.GetProperty("traceId").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Http__a_result__is_the_value_no_content_or_the_problem()
    {
        await using var app = await TestApi.StartAsync(app =>
        {
            app.MapGet("/test/value", () => Result.Success(new { name = "docs" }).ToHttpResult());
            app.MapGet("/test/done", () => Result.Success().ToHttpResult());
            app.MapGet("/test/failed", () => Result.Failure<string>(Error.Forbidden("workspace.role_required", "An editor is needed.")).ToHttpResult());
            app.MapGet("/test/failed-plain", () => Result.Failure(Error.RateLimited("rate.limited", "Slow down.")).ToHttpResult());
        });
        var client = app.GetTestClient();

        var value = await client.GetAsync(new Uri("/test/value", UriKind.Relative), Cancellation);
        var done = await client.GetAsync(new Uri("/test/done", UriKind.Relative), Cancellation);
        var failed = await client.GetAsync(new Uri("/test/failed", UriKind.Relative), Cancellation);
        var failedPlain = await client.GetAsync(new Uri("/test/failed-plain", UriKind.Relative), Cancellation);

        value.StatusCode.Should().Be(HttpStatusCode.OK);
        (await value.Content.ReadFromJsonAsync<JsonElement>(Cancellation)).GetProperty("name").GetString().Should().Be("docs");
        done.StatusCode.Should().Be(HttpStatusCode.NoContent);
        failed.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        failedPlain.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Http__an_unhandled_exception__is_a_problem_document_that_says_nothing_about_the_cause()
    {
        await using var app = await TestApi.StartAsync(app => app.MapGet("/test/throw", string () => throw new InvalidOperationException("The password of the database is hunter2.")));

        var response = await app.GetTestClient().GetAsync(new Uri("/test/throw", UriKind.Relative), Cancellation);
        var body = await response.Content.ReadAsStringAsync(Cancellation);
        var problem = JsonElement.Parse(body);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        body.Should().NotContain("hunter2").And.NotContain("InvalidOperationException");
        problem.GetProperty("code").GetString().Should().Be("internal.error");
        problem.GetProperty("detail").GetString().Should().Be(ProblemMapping.UnexpectedDetail);
        problem.GetProperty("traceId").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Http__a_body_with_a_property_the_request_lacks__is_a_validation_problem_that_names_it__not_an_internal_error()
    {
        await using var app = await TestApi.StartAsync(app => app.MapPost("/test/body", (ProbeBody body) => Results.Ok(body.Name)));

        using var response = await app.GetTestClient().PostAsJsonAsync(new Uri("/test/body", UriKind.Relative), new { name = "a", workspaceId = "t-1" }, Cancellation);
        var problem = JsonElement.Parse(await response.Content.ReadAsStringAsync(Cancellation));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        problem.GetProperty("code").GetString().Should().Be(ApiErrorCodes.RequestInvalid, "the caller sent something wrong; nothing went wrong here");
        problem.GetProperty("retryable").GetBoolean().Should().BeFalse();
        problem.GetProperty("errors").EnumerateObject().Select(error => error.Name).Should().Equal("$.workspaceId");
    }

    private sealed record ProbeBody(string Name);

    [Fact]
    public async Task Http__a_problem__is_titled_in_the_language_of_the_request_and_keeps_its_code()
    {
        await using var app = await TestApi.StartAsync(app =>
        {
            app.MapGet("/test/missing", () => Error.NotFound("dataset.not_found", "There is no such dataset.").ToProblem());
            app.MapGet("/test/throw", string () => throw new InvalidOperationException("Not for the caller."));
        });
        var client = app.GetTestClient();

        async Task<JsonElement> ProblemAsync(string path, string language)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
            request.Headers.AcceptLanguage.ParseAdd(language);
            using var response = await client.SendAsync(request, Cancellation);
            return await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
        }

        var german = await ProblemAsync("/test/missing", "de-DE,en;q=0.5");
        var arabic = await ProblemAsync("/test/throw", "ar");
        var unspoken = await ProblemAsync("/test/missing", "pt-BR");

        german.GetProperty("title").GetString().Should().Be("Die Ressource wurde nicht gefunden.");
        german.GetProperty("code").GetString().Should().Be("dataset.not_found");
        arabic.GetProperty("title").GetString().Should().Be("حدث خطأ غير متوقع.");
        arabic.GetProperty("detail").GetString().Should().Be(ProblemMapping.Texts.Get("unexpectedDetail", CultureInfo.GetCultureInfo("ar")));
        arabic.GetProperty("code").GetString().Should().Be("internal.error");
        unspoken.GetProperty("title").GetString().Should().Be("The resource was not found.");
    }

    [Fact]
    public void Texts__every_language__has_every_problem_text_of_English()
    {
        var english = ProblemMapping.Texts.KeysOf("en").Order(StringComparer.Ordinal).ToList();

        ProblemMapping.Texts.Languages.Should().BeEquivalentTo(PlatformLanguages.Supported);
        foreach (var language in PlatformLanguages.Supported)
        {
            ProblemMapping.Texts.KeysOf(language).Order(StringComparer.Ordinal).Should().Equal(english, "the {0} problem texts are those of English", language);
        }

        foreach (var kind in Enum.GetValues<ErrorKind>())
        {
            ProblemMapping.Texts.KeyOfEnglish(ProblemMapping.ToProblemDetails(new Error("test.code", kind, "A message.")).Title).Should().NotBeNull("the title of {0} is translated", kind);
        }
    }

    [Theory]
    [InlineData("fr-CA,fr;q=0.9,en;q=0.8", "fr")]
    [InlineData("pt-BR,es;q=0.5", "es")]
    [InlineData("ja", "en")]
    [InlineData("de;q=0,ar", "ar")]
    [InlineData("", "en")]
    public void OfAcceptLanguage__is_the_first_language_the_platform_speaks(string header, string expected)
    {
        var accepted = header.Length == 0 ? [] : StringWithQualityHeaderValue.ParseList(header.Split(','));

        PlatformLanguages.OfAcceptLanguage(accepted).Name.Should().Be(expected);
    }

    [Fact]
    public async Task Http__a_path_that_does_not_exist__is_a_problem_document_too()
    {
        await using var app = await TestApi.StartAsync();

        var response = await app.GetTestClient().GetAsync(new Uri("/rag/v1/nothing-here", UriKind.Relative), Cancellation);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        problem.GetProperty("status").GetInt32().Should().Be(404);
        problem.GetProperty("traceId").GetString().Should().NotBeNullOrEmpty();
    }
}

/// <summary>
/// The API description (FR-API-006): generated by the host, with what the transformer adds, and committed as
/// <c>openapi/v1.json</c>, which the breaking-change check (<c>./build.ps1 openapi-check</c>) compares with.
/// </summary>
[Trait("Category", "Component")]
public sealed class OpenApiDocumentTests
{
    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true };

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Document__has_the_security_schemes_the_problem_schema_and_every_error_code()
    {
        await using var app = await TestApi.StartAsync();

        var document = await app.GetTestClient().GetFromJsonAsync<JsonElement>(new Uri("/openapi/v1.json", UriKind.Relative), Cancellation);
        var components = document.GetProperty("components");

        document.GetProperty("info").GetProperty("title").GetString().Should().Be("Prism-RAG API");
        components.GetProperty("securitySchemes").EnumerateObject().Select(scheme => scheme.Name).Should().Contain(["accessToken", "apiKey"]);
        components.GetProperty("schemas").GetProperty("Problem").GetProperty("properties").EnumerateObject().Select(property => property.Name).Should().Contain(["code", "traceId", "errors"]);
        // The codes of the server package, which writes the description: a debug host also compiles in the test plugins,
        // whose codes no shipped host answers with (build/Plugins.props).
        var codes = ErrorCodeCatalog.Of(typeof(PrismRag.Server.PrismRagOpenApiTransformer).Assembly);
        document.GetProperty("x-error-codes").EnumerateArray().Select(code => code.GetString()).Should().Equal(codes);
        codes.Should().Contain([PrismRag.Access.Contracts.AccessErrorCodes.TenantMissing, PrismRag.Abstractions.Operations.SettingErrorCodes.Invalid, ApiErrorCodes.RateLimitExceeded]);

        // A compiled-in plugin's codes are listed whether or not an earlier test loaded its assembly (D-R1-31). The only
        // plugin that declared codes, the declarative agent adapter, was deleted in C0.6; ErrorCodeCatalog still walks them.
    }

    [Fact]
    public async Task Document__equals_the_committed_description__and_is_written_for_the_breaking_change_check()
    {
        await using var app = await TestApi.StartAsync();
        var root = SolutionRoot();

        var current = Normalise(await app.GetTestClient().GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative), Cancellation));
        var output = Path.Combine(root, "artifacts", "openapi", "v1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await File.WriteAllTextAsync(output, current, Cancellation);
        var committed = Path.Combine(root, "openapi", "v1.json");

        File.Exists(committed).Should().BeTrue("openapi/v1.json is committed; run ./build.ps1 openapi-check -Update to write it");
        Normalise(await File.ReadAllTextAsync(committed, Cancellation)).Should().Be(current, "the committed description must be the one the host generates; run ./build.ps1 openapi-check -Update and commit the result");
    }

    // Indented, with LF line ends, so that the committed file reads and diffs well.
    private static string Normalise(string json) =>
        JsonSerializer.Serialize(JsonElement.Parse(json), _indented).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";

    private static string SolutionRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("No PrismRag.slnx above " + AppContext.BaseDirectory);
    }
}

[Trait("Category", "Component")]
public sealed class SkeletonHostTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Health__a_host_with_the_in_memory_plugin__is_live_and_ready()
    {
        await using var app = await TestApi.StartAsync();
        var client = app.GetTestClient();

        var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative), Cancellation);
        var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Cancellation);

        live.StatusCode.Should().Be(HttpStatusCode.OK);
        ready.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ready.Content.ReadAsStringAsync(Cancellation)).Should().Be("Healthy");
    }

    [Fact]
    public async Task Health__an_unhealthy_plugin_behind_a_selected_port__makes_the_host_not_ready_but_leaves_it_live()
    {
        await using var app = await TestApi.StartAsync();
        var client = app.GetTestClient();
        app.Services.GetRequiredService<PluginRegistry>().ReportHealth(InMemoryPlugin.PluginId, HealthReport.Unhealthy("The store is gone."), TimeProvider.System.GetUtcNow());

        var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative), Cancellation);
        var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Cancellation);

        live.StatusCode.Should().Be(HttpStatusCode.OK, "the process itself is fine and must not be restarted for this");
        ready.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task Health__a_degraded_plugin__leaves_the_host_ready()
    {
        await using var app = await TestApi.StartAsync();
        app.Services.GetRequiredService<PluginRegistry>().ReportHealth(InMemoryPlugin.PluginId, HealthReport.Degraded("Slow."), TimeProvider.System.GetUtcNow());

        var ready = await app.GetTestClient().GetAsync(new Uri("/health/ready", UriKind.Relative), Cancellation);

        ready.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ready.Content.ReadAsStringAsync(Cancellation)).Should().Be("Degraded");
    }

    [Fact]
    public async Task SystemInfo__returns_the_version_the_roles_and_the_plugins()
    {
        await using var app = await TestApi.StartAsync(settings: [new("Prism:Rag:Host:Roles", "ingestion,scheduler")]);

        var info = await app.GetTestClient().GetFromJsonAsync<JsonElement>(new Uri("/rag/v1/system/info", UriKind.Relative), Cancellation);

        info.GetProperty("product").GetString().Should().Be("Prism-RAG");
        info.GetProperty("version").GetString().Should().MatchRegex(@"^\d+\.\d+\.\d+");
        info.GetProperty("environment").GetString().Should().Be("Test");
        info.GetProperty("roles").EnumerateArray().Select(role => role.GetString()).Should().Equal("api", "ingestion", "scheduler");
        var plugin = info.GetProperty("plugins").EnumerateArray().Should().ContainSingle().Subject;
        plugin.GetProperty("id").GetString().Should().Be("testing.memory");
        plugin.GetProperty("status").GetString().Should().Be("enabled");
        plugin.GetProperty("implements").EnumerateArray().Select(port => port.GetString()).Should().Contain(["SearchIndex", "BlobStore"]);
        info.GetProperty("telemetry").GetProperty("exporting").GetBoolean().Should().BeFalse("no OTLP endpoint is configured in this test");
        info.GetProperty("telemetry").GetProperty("serviceName").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task SystemInfo__names_the_configured_service_and_the_plugin_health()
    {
        await using var app = await TestApi.StartAsync(settings: [new("OTEL_SERVICE_NAME", "prismrag-api-test")]);
        app.Services.GetRequiredService<PluginRegistry>().ReportHealth(InMemoryPlugin.PluginId, HealthReport.Degraded("Slow."), TimeProvider.System.GetUtcNow());

        var info = await app.GetTestClient().GetFromJsonAsync<JsonElement>(new Uri("/rag/v1/system/info", UriKind.Relative), Cancellation);

        info.GetProperty("telemetry").GetProperty("serviceName").GetString().Should().Be("prismrag-api-test");
        info.GetProperty("plugins").EnumerateArray().Single().GetProperty("health").GetString().Should().Be("degraded");
    }

    [Fact]
    public async Task EndpointMetadata__every_api_route_of_the_host__declares_what_it_requires()
    {
        await using var app = await TestApi.StartAsync();

        var routes = EndpointSecurityMetadata.Describe(((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app).DataSources);

        EndpointSecurityMetadata.Undeclared(((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app).DataSources).Should().BeEmpty();
        routes.Should().Contain(route => route.Pattern == "/rag/v1/system/info" && route.Security is AnonymousEndpoint);
        routes.Should().Contain(route => route.Pattern.TrimEnd('/') == "/rag/v1/datasets/{datasetId}/grants" && route.Security is PermissionEndpoint, "a group's own route ends with a slash");
    }

    [Fact]
    public async Task OpenApi__the_description_is_served_and_lists_the_endpoint()
    {
        await using var app = await TestApi.StartAsync();

        var document = await app.GetTestClient().GetFromJsonAsync<JsonElement>(new Uri("/openapi/v1.json", UriKind.Relative), Cancellation);

        document.GetProperty("openapi").GetString().Should().StartWith("3.");
        document.GetProperty("paths").GetProperty("/rag/v1/system/info").GetProperty("get").GetProperty("operationId").GetString().Should().Be("GetSystemInfo");
    }

    [Fact]
    public async Task Start__a_host_without_plugins__fails_and_names_the_first_missing_port()
    {
        var act = () => TestApi.StartAsync(withPlugins: false);

        var exception = (await act.Should().ThrowAsync<PluginLoadException>()).Which;
        // Which port is resolved first follows the order the modules register their start-up services in (the
        // retention job's blob purger has come first since WP-9.3), so the test asks only that a port is named.
        exception.Setting.Should().MatchRegex("^Prism:Rag:Plugins:[A-Za-z]+:Provider$");
        exception.Message.Should().Contain(exception.Setting);
    }

    [Fact]
    public async Task Request__produces_a_server_activity_whose_trace_id_is_the_one_in_a_problem_document()
    {
        var recorded = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (recorded)
                {
                    recorded.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        await using var app = await TestApi.StartAsync();
        var client = app.GetTestClient();

        var response = await client.GetAsync(new Uri("/rag/v1/system/info", UriKind.Relative), Cancellation);
        var problem = await client.GetAsync(new Uri("/rag/v1/nothing-here", UriKind.Relative), Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var traceId = (await problem.Content.ReadFromJsonAsync<JsonElement>(Cancellation)).GetProperty("traceId").GetString();

        // An activity ends a moment after its response is sent, so the test waits for both. The listener hears every
        // test's requests in the process, so it waits for these two by route and by trace, not by count.
        await PrismRag.Testing.Infrastructure.Eventually.BecomesTrueAsync(
            () =>
            {
                lock (recorded)
                {
                    return recorded.Any(activity => (string?)activity.GetTagItem("http.route") == "/rag/v1/system/info")
                        && recorded.Any(activity => activity.TraceId.ToString() == traceId);
                }
            },
            "the activities of both requests",
            cancellationToken: Cancellation);
        Activity[] activities;
        lock (recorded)
        {
            activities = [.. recorded];
        }

        var served = activities.Should().Contain(activity => (string?)activity.GetTagItem("http.route") == "/rag/v1/system/info").Subject;
        served.Kind.Should().Be(ActivityKind.Server);
        activities.Where(activity => activity.TraceId.ToString() == traceId).Should().ContainSingle("the trace id in a problem document is the id of the request's trace")
            .Which.Kind.Should().Be(ActivityKind.Server);
    }
}
