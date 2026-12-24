using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel;

namespace PrismRag.Api.Tests;

/// <summary>
/// The compatibility policy of the API (NFR-COMP-001; WP-9.12): a deprecated operation says so in every answer with the
/// <c>Deprecation</c> and <c>Sunset</c> headers and a link to its successor, is marked <c>deprecated</c> in the API
/// description with the same dates, and cannot be given a sunset less than twelve months after its deprecation.
/// </summary>
[Trait("Category", "Component")]
public sealed class ApiDeprecationTests
{
    private static readonly DateTimeOffset _since = new(2027, 1, 15, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _sunset = new(2028, 1, 31, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static Task<WebApplication> StartAsync() => TestApi.StartAsync(app =>
    {
        app.MapGet("/test-deprecation/old", () => Results.Ok(new { kept = true }))
            .WithName("OldTestOperation").WithSummary("An operation kept for older clients.")
            .Deprecated(new ApiDeprecation(_since, _sunset, "/test-deprecation/new"));
        app.MapGet("/test-deprecation/old-missing", () => Error.NotFound("dataset.not_found", "There is no such dataset.").ToProblem())
            .WithName("OldMissingTestOperation")
            .Deprecated(new ApiDeprecation(_since, _sunset));
        app.MapGet("/test-deprecation/new", () => Results.Ok(new { kept = true })).WithName("NewTestOperation");
    });

    [Fact]
    public async Task A_deprecated_operation__answers_with_the_deprecation__the_sunset_and_its_successor()
    {
        await using var app = await StartAsync();

        using var response = await app.GetTestClient().GetAsync(new Uri("/test-deprecation/old", UriKind.Relative), Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("Deprecation").Should().Equal(string.Create(CultureInfo.InvariantCulture, $"@{_since.ToUnixTimeSeconds()}"));
        response.Headers.GetValues("Sunset").Should().Equal("Mon, 31 Jan 2028 00:00:00 GMT");
        response.Headers.GetValues("Link").Should().Contain("</test-deprecation/new>; rel=\"successor-version\"");
    }

    [Fact]
    public async Task A_deprecated_operation__says_so_in_an_error_answer_too()
    {
        await using var app = await StartAsync();

        using var response = await app.GetTestClient().GetAsync(new Uri("/test-deprecation/old-missing", UriKind.Relative), Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Headers.GetValues("Deprecation").Should().ContainSingle();
        response.Headers.GetValues("Sunset").Should().ContainSingle();
        response.Headers.Contains("Link").Should().BeFalse("this operation has no successor");
    }

    [Fact]
    public async Task An_operation_that_is_not_deprecated__carries_no_deprecation_header()
    {
        await using var app = await StartAsync();

        using var response = await app.GetTestClient().GetAsync(new Uri("/test-deprecation/new", UriKind.Relative), Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.Contains("Deprecation").Should().BeFalse();
        response.Headers.Contains("Sunset").Should().BeFalse();
    }

    [Fact]
    public async Task A_deprecated_operation__is_marked_in_the_description_with_its_dates_and_successor()
    {
        await using var app = await StartAsync();

        var document = await app.GetTestClient().GetFromJsonAsync<JsonElement>(new Uri("/openapi/v1.json", UriKind.Relative), Cancellation);
        var old = document.GetProperty("paths").GetProperty("/test-deprecation/old").GetProperty("get");
        var current = document.GetProperty("paths").GetProperty("/test-deprecation/new").GetProperty("get");

        old.GetProperty("deprecated").GetBoolean().Should().BeTrue();
        old.GetProperty("x-deprecated-since").GetString().Should().Be("2027-01-15T00:00:00Z");
        old.GetProperty("x-sunset").GetString().Should().Be("2028-01-31T00:00:00Z");
        old.GetProperty("x-successor").GetString().Should().Be("/test-deprecation/new");
        old.GetProperty("description").GetString().Should().Contain("Deprecated on 2027-01-15; it may be removed after 2028-01-31. Use /test-deprecation/new instead.");
        current.TryGetProperty("deprecated", out _).Should().BeFalse();
    }

    [Fact]
    public void A_sunset_less_than_twelve_months_after_the_deprecation__is_refused()
    {
        var act = () => new ApiDeprecation(_since, _since.AddMonths(12).AddDays(-1));

        act.Should().Throw<ArgumentException>().WithMessage("*at least 12 months*cannot be removed before 2028-01-15*");
        new ApiDeprecation(_since, _since.AddMonths(12)).Sunset.Should().Be(_since.AddMonths(12));
    }

    [Fact]
    public void Every_operation_deprecated_in_the_committed_description__keeps_the_twelve_months_and_names_its_dates()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "PrismRag.slnx")))
        {
            root = root.Parent;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root!.FullName, "openapi", "v1.json")));
        var deprecated = document.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(path => path.Value.EnumerateObject().Select(operation => (Path: path.Name, Operation: operation.Value)))
            .Where(item => item.Operation.ValueKind == JsonValueKind.Object && item.Operation.TryGetProperty("deprecated", out var flag) && flag.GetBoolean())
            .ToList();

        foreach (var (path, operation) in deprecated)
        {
            var since = DateTimeOffset.Parse(operation.GetProperty("x-deprecated-since").GetString()!, CultureInfo.InvariantCulture);
            var sunset = DateTimeOffset.Parse(operation.GetProperty("x-sunset").GetString()!, CultureInfo.InvariantCulture);
            sunset.Should().BeOnOrAfter(since.AddMonths(ApiDeprecation.MinimumSupportMonths), "{0} is kept for at least twelve months", path);
        }
    }
}
