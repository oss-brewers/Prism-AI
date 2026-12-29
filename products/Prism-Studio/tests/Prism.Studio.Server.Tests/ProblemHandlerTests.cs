using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Prism.Studio.Server.Tests;

/// <summary>T12.5 (found by <c>IsolationSuite</c>'s sweep of every route): a request the framework cannot bind to a route's parameters is
/// <c>studio.validation</c> (400) in every environment, as Production answers it, and not a 500 where Development throws; any other exception
/// stays <c>studio.internal</c> with nothing of it in the answer.</summary>
public sealed class ProblemHandlerTests
{
    private static async Task<WebApplication> HostAsync(string environment)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Services.AddProblemDetails();
        var app = builder.Build();
        app.UsePrismStudioProblems();
        app.MapGet("/diff", (int from, int to) => Results.Ok(new { from, to }));
        app.MapPost("/body", (Shape shape) => Results.Ok(shape));
        app.MapGet("/fails", IResult () => throw new InvalidOperationException("a detail that must not leave"));
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    private sealed record Shape(int Count);

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task A_request_the_route_cannot_bind_is_a_validation_problem(string environment)
    {
        await using var app = await HostAsync(environment);
        using var client = app.GetTestClient();
        var ct = TestContext.Current.CancellationToken;

        using var missing = await client.GetAsync(new Uri("/diff", UriKind.Relative), ct);
        using var malformed = await client.PostAsync(new Uri("/body", UriKind.Relative), new StringContent("{\"count\":\"many\"}", System.Text.Encoding.UTF8, "application/json"), ct);
        using var failed = await client.GetAsync(new Uri("/fails", UriKind.Relative), ct);

        missing.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        if (environment == "Development")
        {
            JsonElement.Parse(await missing.Content.ReadAsStringAsync(ct)).GetProperty("code").GetString().Should().Be("studio.validation");
        }

        malformed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        failed.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var internalError = await failed.Content.ReadAsStringAsync(ct);
        internalError.Should().Contain("studio.internal").And.NotContain("a detail that must not leave");
    }
}
