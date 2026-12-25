using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Planes;

namespace Prism.Studio.Infrastructure.Tests;

/// <summary>T3.5: the API conventions forked from Prism-RAG: problems of L09, section 6, and the endpoint modules.</summary>
public sealed class ApiConventionsTests
{
    [Fact]
    public void A_problem_has_the_code_its_status_retryable_and_the_trace()
    {
        var error = new Error("studio.session.busy", "The session is busy.", ErrorKind.Conflict)
        {
            Retryable = true,
            Fields = [new FieldError("session", "busy", "Busy.")],
            Details = new Dictionary<string, string> { ["run"] = "run_1" },
        };
        var problem = ProblemMapping.ToProblemDetails(error, "trace-1");
        problem.Status.Should().Be(409);
        problem.Type.Should().Be("https://prism.example/errors/studio.session.busy");
        problem.Detail.Should().Be("The session is busy.");
        problem.Extensions["code"].Should().Be("studio.session.busy");
        problem.Extensions["retryable"].Should().Be(true);
        problem.Extensions["traceId"].Should().Be("trace-1");
        problem.Extensions.Should().ContainKey("errors").And.ContainKey("details");
    }

    [Fact]
    public void An_unexpected_error_says_nothing_of_itself()
    {
        var problem = ProblemMapping.ToProblemDetails(new Error("boom", "a connection string", ErrorKind.Unexpected) { Details = new Dictionary<string, string> { ["x"] = "y" } });
        problem.Status.Should().Be(500);
        problem.Extensions["code"].Should().Be(ProblemMapping.UnexpectedCode);
        problem.Detail.Should().NotContain("connection");
        problem.Extensions.Should().NotContainKey("details");
    }

    [Fact]
    public void Every_kind_has_a_title() =>
        Enum.GetValues<ErrorKind>().Select(ProblemMapping.TitleOf).Should().OnlyContain(t => t.EndsWith('.')).And.OnlyHaveUniqueItems();

    private static async Task<(int Status, string Body, HttpResponse Response)> RunAsync(IResult result)
    {
        var services = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Response.Body = new MemoryStream();
        await result.ExecuteAsync(http);
        http.Response.Body.Position = 0;
        return (http.Response.StatusCode, await new StreamReader(http.Response.Body).ReadToEndAsync(), http.Response);
    }

    [Fact]
    public async Task A_rate_limit_carries_retry_after_and_a_result_answers_its_value_or_its_problem()
    {
        var (status, body, response) = await RunAsync(new Error("quota.exceeded", "Spent.", ErrorKind.Limit) { Details = new Dictionary<string, string> { ["retryAfter"] = "30" } }.ToProblem());
        status.Should().Be(429);
        response.Headers.RetryAfter.ToString().Should().Be("30");
        JsonElement.Parse(body).GetProperty("code").GetString().Should().Be("quota.exceeded");

        (await RunAsync(Result.Success(7).ToHttpResult())).Status.Should().Be(200);
        (await RunAsync(Result.Failure<int>(StudioErrors.Create(StudioErrors.NotFound, "No.")).ToHttpResult())).Status.Should().Be(404);
    }

    private sealed class Module : IEndpointModule
    {
        public void MapEndpoints(IEndpointRouteBuilder endpoints)
        {
            endpoints.MapWorkspaceGroup("things", "Things").MapGet("/{id}", (string id) => id == "down"
                ? throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnavailable, "Down.") with { Retryable = true })
                : Results.Ok(id));
            endpoints.MapApiGroup("/me", "Me").MapGet("/", () => "me");
        }
    }

    [Fact]
    public async Task Modules_are_mapped_under_the_api_and_a_planes_refusal_is_its_problem()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseSetting("urls", "http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddEndpointModule<Module>().AddEndpointModule<Module>();
        builder.Services.AddProblemDetails();
        await using var app = builder.Build();
        app.MapPrismStudioEndpoints();
        app.Services.GetServices<IEndpointModule>().Should().ContainSingle("a module is registered once");
        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText).ToList();
        routes.Should().Contain("/api/v1/workspaces/{workspace}/things/{id}").And.Contain("/api/v1/me/");

        var filter = new PlaneProblemFilter();
        var http = new DefaultHttpContext { RequestServices = app.Services };
        var context = EndpointFilterInvocationContext.Create(http);
        var answer = await filter.InvokeAsync(context, _ => throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnavailable, "Down.")));
        answer.Should().BeAssignableTo<IResult>();
        (await filter.InvokeAsync(context, _ => ValueTask.FromResult<object?>("fine"))).Should().Be("fine");
    }
}
