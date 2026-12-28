using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Api.Tests;

/// <summary>
/// The shape of an error (C6.6; L10, section 7): every problem has a stable code, says whether the same request may
/// succeed later, and carries the trace identifier; every code the description lists is written as the catalogue writes
/// codes, a module and a reason in lower case.
/// </summary>
[Trait("Category", "Component")]
public sealed partial class ErrorShapeTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("GET", "/rag/v1/datasets", null)]
    [InlineData("POST", "/rag/v1/retrieval", "{\"question\":\"x\"}")]
    [InlineData("GET", "/rag/v1/catalog/strategies", null)]
    [InlineData("GET", "/rag/v1/test/throws", null)]
    [InlineData("GET", "/rag/v1/test/unavailable", null)]
    public async Task Every_problem__has_a_code__says_whether_to_retry__and_carries_the_trace(string method, string path, string? body)
    {
        await using var app = await TestApi.StartAsync(map: app =>
        {
            app.MapGet("/rag/v1/test/throws", IResult () => throw new InvalidOperationException("boom"));
            app.MapGet("/rag/v1/test/unavailable", () => Results.Problem(statusCode: 503, extensions: new Dictionary<string, object?> { [ProblemMapping.CodeExtension] = "dependency.unavailable" }));
        });
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative)) { Content = body is null ? null : new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

        using var response = await client.SendAsync(request, Cancellation);
        var problem = JsonElement.Parse(await response.Content.ReadAsStringAsync(Cancellation));

        ((int)response.StatusCode).Should().BeGreaterThanOrEqualTo(400);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        problem.GetProperty("code").GetString().Should().MatchRegex(CodePattern().ToString());
        problem.GetProperty("traceId").GetString().Should().NotBeNullOrEmpty();
        problem.GetProperty("retryable").GetBoolean().Should().Be(response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests or HttpStatusCode.GatewayTimeout or HttpStatusCode.BadGateway or HttpStatusCode.RequestTimeout);
    }

    [Fact]
    public async Task A_problem_that_says_whether_to_retry__keeps_what_it_says()
    {
        await using var app = await TestApi.StartAsync(map: app =>
            app.MapGet("/rag/v1/test/gateway", () => Results.Problem(statusCode: 503, extensions: new Dictionary<string, object?> { [ProblemMapping.CodeExtension] = "gateway.model_unavailable", [ProblemMapping.RetryableExtension] = false })));

        using var response = await app.GetTestClient().GetAsync(new Uri("/rag/v1/test/gateway", UriKind.Relative), Cancellation);
        var body = JsonElement.Parse(await response.Content.ReadAsStringAsync(Cancellation));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        body.GetProperty("code").GetString().Should().Be("gateway.model_unavailable");
        body.GetProperty("retryable").GetBoolean().Should().BeFalse("Prism Gateway's own answer passes through");
    }

    [Fact]
    public async Task Every_code_the_description_lists__is_written_as_the_catalogue_writes_codes()
    {
        await using var app = await TestApi.StartAsync();

        var document = await app.GetTestClient().GetFromJsonAsync<JsonElement>(new Uri("/openapi/v1.json", UriKind.Relative), Cancellation);

        document.GetProperty("x-error-codes").EnumerateArray().Select(code => code.GetString()!).Should().OnlyContain(code => CodePattern().IsMatch(code));
    }

    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*)*$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
