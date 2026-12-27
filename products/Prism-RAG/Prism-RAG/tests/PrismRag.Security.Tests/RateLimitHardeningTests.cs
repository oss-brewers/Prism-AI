using PrismRag.Abstractions.Operations;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Security.Tests;

/// <summary>
/// The rate limits the review tuned (threat T10, design document 07, section 6, WP-9.10): the inference class per
/// credential, the compatible surfaces under it, the requests in flight per workspace for inference and uploads, and the
/// public embed routes partitioned by the credential the authentication accepted rather than by the header as sent.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed class RateLimitHardeningTests(PostgresFixture server) : IAsyncLifetime
{
    private static TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static int _inFlight;

    private SecurityHost _host = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _host = await SecurityHost.StartAsync(server, new SecurityHostOptions
    {
        Endpoints = app =>
        {
            app.MapGet("/api/v1/security-suite/inference", HoldAsync)
                .RequireSignedIn("The security suite's inference route, held open to fill a workspace's places.")
                .InClass(EndpointClass.Inference);
            app.MapPost("/api/v1/security-suite/upload", HoldAsync)
                .RequireSignedIn("The security suite's upload route, held open to fill a workspace's places.")
                .WithStreamedBody(_ => 1024);
        },
    });

    public async ValueTask DisposeAsync()
    {
        _gate.TrySetResult();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task The_compatible_surfaces__are_limited_as_inference_per_credential()
    {
        var owner = await _host.SignUpAsync("inference");
        var key = await _host.KeyAsync(owner, await SecurityHost.PersonalWorkspaceAsync(owner), "agents:run");
        await SetAsync(ApiSettings.InferencePerMinute, 2);
        try
        {
            using var first = await key.SendAsync(HttpMethod.Get, "/openai/v1/models");
            using var second = await key.SendAsync(HttpMethod.Get, "/openai/v1/models");
            using var third = await key.SendAsync(HttpMethod.Get, "/openai/v1/models");
            using var mcp = await key.SendAsync(HttpMethod.Post, "/mcp", new { jsonrpc = "2.0", id = 1, method = "ping" });

            first.StatusCode.Should().Be(HttpStatusCode.OK);
            second.StatusCode.Should().Be(HttpStatusCode.OK);
            third.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
            third.Headers.RetryAfter.Should().NotBeNull();
            (await SecurityHost.CodeOfAsync(third)).Should().Be(RateLimitingMiddleware.Code);
            mcp.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "the MCP server is inference too, under the same credential");
        }
        finally
        {
            await SetAsync(ApiSettings.InferencePerMinute, 1_000_000);
        }
    }

    [Theory]
    [InlineData("inference")]
    [InlineData("upload")]
    public async Task A_workspace__has_no_more_requests_in_flight_than_its_limit(string kind)
    {
        var owner = await _host.SignUpAsync($"concurrency-{kind}");
        var workspace = await SecurityHost.PersonalWorkspaceAsync(owner);
        var setting = kind == "inference" ? ApiSettings.InferenceConcurrencyPerWorkspace : ApiSettings.UploadConcurrencyPerWorkspace;
        await SetAsync(setting, 1);
        _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Volatile.Write(ref _inFlight, 0);
            var held = SendAsync(owner, kind, workspace);
            await Eventually.BecomesTrueAsync(() => Task.FromResult(Volatile.Read(ref _inFlight) == 1), "the first request holds the workspace's one place", TimeSpan.FromSeconds(10), Cancellation);
            using var refused = await SendAsync(owner, kind, workspace);

            refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
            refused.Headers.RetryAfter.Should().NotBeNull();
            _gate.TrySetResult();
            using var released = await held;
            using var after = await SendAsync(owner, kind, workspace);

            released.StatusCode.Should().Be(HttpStatusCode.OK);
            after.StatusCode.Should().Be(HttpStatusCode.OK, "the place is free once the request has ended");
        }
        finally
        {
            _gate.TrySetResult();
            await SetAsync(setting, setting.Default);
        }
    }

    [Fact]
    public async Task The_public_routes__count_invalid_tokens_against_the_address__however_they_vary()
    {
        await SetAsync(ApiSettings.PublicEmbedPerMinute, 2);
        try
        {
            var statuses = new List<HttpStatusCode>();
            using var client = _host.App.GetTestClient();
            client.BaseAddress = new Uri("https://localhost");
            for (var attempt = 0; attempt < 3; attempt++)
            {
                // Each request a token of its own, none of them valid: they share the window of their address.
                using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/public/assistants/ast_none");
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", $"forged-{IdFactory.System.NewGuid():N}");
                using var response = await client.SendAsync(request, Cancellation);
                statuses.Add(response.StatusCode);
            }

            statuses.Last().Should().Be(HttpStatusCode.TooManyRequests);
        }
        finally
        {
            await SetAsync(ApiSettings.PublicEmbedPerMinute, ApiSettings.PublicEmbedPerMinute.Default);
        }
    }

    private static async Task<IResult> HoldAsync()
    {
        Interlocked.Increment(ref _inFlight);
        await _gate.Task;
        return Results.Ok();
    }

    private async Task SetAsync<T>(SettingKey<T> setting, T value)
        where T : notnull
    {
        var changed = await _host.App.Services.GetRequiredService<ISettings>().SetAsync(setting, value, null, Cancellation);
        changed.IsSuccess.Should().BeTrue(changed.IsFailure ? changed.Error.Message : string.Empty);
    }

    private static Task<HttpResponseMessage> SendAsync(Caller caller, string kind, WorkspaceId workspace) =>
        kind == "inference"
            ? caller.SendAsync(HttpMethod.Get, "/api/v1/security-suite/inference", workspace: workspace)
            : caller.SendAsync(HttpMethod.Post, "/api/v1/security-suite/upload", new ByteArrayContent([1, 2, 3]), workspace);
}
