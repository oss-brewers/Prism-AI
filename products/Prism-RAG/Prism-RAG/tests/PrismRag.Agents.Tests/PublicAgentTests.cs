using PrismRag.Abstractions.Operations;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Agents.Contracts;
using PrismRag.Client;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Agents.Tests;

/// <summary>Publishing an agent and what an embed token opens on it (FR-AGT-053, FR-ID-031).</summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class PublicAgentEndpointsTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    private const string Origin = "https://shop.example.com";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_embed_token__opens_its_published_public_agent__runs_it_in_a_session_of_its_own__and_answers_its_requests()
    {
        using var owner = await fixture.OwnerAsync();
        var canvas = RunCanvases.Of(
            [RunCanvases.Begin(new { name = "topic", type = "text" }), RunCanvases.Node("ask", "test.ask", new { prompt = "Which colour?" }), RunCanvases.Node("say", "test.say", new { text = "You chose {{ask.answer}}" })],
            [RunCanvases.Edge("begin", "ask"), RunCanvases.Edge("ask", "say")]);
        var agent = await AgentsHost.PublishedAgentAsync(owner, canvas);
        var token = await OpenAsync(owner, agent, exposeInputs: true);
        using var visitor = Visitor(token);

        var (described, description, _) = await AgentsHost.SendAsync(visitor, HttpMethod.Get, $"api/v1/public/agents/{agent}");
        var started = await AgentsHost.StreamAsync(visitor, HttpMethod.Post, $"api/v1/public/agents/{agent}/runs", new { query = "hello", inputs = new { topic = "paint" } });
        var request = started.Events.Single(found => found.Type == "input.requested").Data.GetProperty("data").GetProperty("requestId").GetString();
        var resumed = await AgentsHost.StreamAsync(visitor, HttpMethod.Post, $"api/v1/public/agents/{agent}/runs/{started.Run}/responses", new { requestId = request, payload = "blue" });
        var next = await AgentsHost.StreamAsync(visitor, HttpMethod.Post, $"api/v1/public/agents/{agent}/runs", new { query = "again", session = started.Session });
        var (_, ownSessions, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/sessions");
        var (ownStart, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "mine", session = started.Session, stream = false });
        var (testMode, _, _) = await AgentsHost.SendAsync(visitor, HttpMethod.Post, $"api/v1/public/agents/{agent}/runs", new { query = "x", mode = "test" });
        using var upload = new ByteArrayContent(Encoding.UTF8.GetBytes("notes"));
        upload.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using var uploaded = await visitor.Http.PostAsync(new Uri($"api/v1/public/agents/{agent}/attachments?name=notes.txt", UriKind.Relative), upload, Cancellation);

        described.Should().Be(HttpStatusCode.OK, description.ToString());
        description.GetProperty("name").GetString().Should().NotBeNullOrEmpty();
        description.GetProperty("inputs").EnumerateArray().Select(field => field.GetProperty("name").GetString()).Should().Equal("topic");
        started.Status.Should().Be(HttpStatusCode.OK, started.Text);
        resumed.Content.Should().Be("You chose blue");
        next.Status.Should().Be(HttpStatusCode.OK, next.Text);
        next.Session.Should().Be(started.Session, "the visitor continues the session the token's earlier run began");
        ownSessions.EnumerateArray().Should().BeEmpty("an embed's sessions are not the owner's own");
        ownStart.Should().Be(HttpStatusCode.NotFound, "a member cannot continue an embed's session");
        testMode.Should().Be(HttpStatusCode.BadRequest);
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_token_for_another_agent__an_origin_not_allowed__a_management_route__a_closed_agent__and_a_revoked_token__are_refused()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("public"));
        var other = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("other"));
        var token = await OpenAsync(owner, agent);
        var otherToken = await OpenAsync(owner, other);
        using var visitor = Visitor(token);
        using var wrongAgent = Visitor(otherToken);
        using var elsewhere = Visitor(token, "https://evil.example.org");

        var (crossed, _, _) = await AgentsHost.SendAsync(wrongAgent, HttpMethod.Get, $"api/v1/public/agents/{agent}");
        var (crossedRun, _, _) = await AgentsHost.SendAsync(wrongAgent, HttpMethod.Post, $"api/v1/public/agents/{agent}/runs", new { query = "x" });
        var (origin, _, _) = await AgentsHost.SendAsync(elsewhere, HttpMethod.Get, $"api/v1/public/agents/{agent}");
        var (management, _, _) = await AgentsHost.SendAsync(visitor, HttpMethod.Get, $"api/v1/agents/{agent}");
        var (respondElsewhere, _, _) = await AgentsHost.SendAsync(visitor, HttpMethod.Post, $"api/v1/public/agents/{agent}/runs/{RunIdText()}/responses", new { requestId = "r", payload = "x" });
        await AgentsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/agents/{other}/publishing", new { @public = false, exposeInputs = false });
        var (closed, closedBody, _) = await AgentsHost.SendAsync(wrongAgent, HttpMethod.Get, $"api/v1/public/agents/{other}");
        var (closedUpload, _, _) = await AgentsHost.SendAsync(wrongAgent, HttpMethod.Post, $"api/v1/public/agents/{other}/attachments?name=x.txt", "\"x\"");
        var (closedRespond, _, _) = await AgentsHost.SendAsync(wrongAgent, HttpMethod.Post, $"api/v1/public/agents/{other}/runs/{RunIdText()}/responses", new { requestId = "r", payload = "x" });
        var tokenId = await IssueAsync(owner, agent);
        var (revoked, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/agents/{agent}/embed-tokens/{tokenId.Id}");
        using var revokedVisitor = Visitor(tokenId.Token);
        var (afterRevoke, _, _) = await AgentsHost.SendAsync(revokedVisitor, HttpMethod.Get, $"api/v1/public/agents/{agent}");
        var (revokeAgain, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/agents/{agent}/embed-tokens/{tokenId.Id}");
        var (revokeOther, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/agents/{other}/embed-tokens/{tokenId.Id}");

        (crossed, crossedRun, origin, management).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.Unauthorized));
        respondElsewhere.Should().Be(HttpStatusCode.NotFound);
        (closed, closedBody.GetProperty("code").GetString()).Should().Be((HttpStatusCode.NotFound, AgentsErrors.NotPublic));
        (closedUpload, closedRespond).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.NotFound));
        (revoked, afterRevoke, revokeAgain, revokeOther).Should().Be((HttpStatusCode.NoContent, HttpStatusCode.NotFound, HttpStatusCode.NoContent, HttpStatusCode.NotFound), "revoking again changes nothing; a token of another agent is none of this one's");
    }

    [Fact]
    public async Task Publishing_needs_a_published_version__a_token_needs_a_public_agent__and_only_an_editor_publishes()
    {
        using var owner = await fixture.OwnerAsync();
        using var viewer = await fixture.MemberAsync("viewer");
        var draft = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("x"), sharing: "workspace", publish: false);
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("x"), sharing: "workspace");

        var (unpublished, unpublishedBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/agents/{draft}/publishing", new { @public = true, exposeInputs = false });
        var (early, earlyBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/embed-tokens", new { allowedOrigins = new[] { Origin }, expiresAt = Later() });
        var (read, settings, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Get, $"api/v1/agents/{agent}/publishing");
        var (viewerSets, _, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Put, $"api/v1/agents/{agent}/publishing", new { @public = true, exposeInputs = true });
        var (opened, openedBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/agents/{agent}/publishing", new { @public = true, exposeInputs = false });
        var (viewerIssues, _, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Post, $"api/v1/agents/{agent}/embed-tokens", new { allowedOrigins = new[] { Origin }, expiresAt = Later() });
        var (badOrigins, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/embed-tokens", new { allowedOrigins = new[] { "not an origin" }, expiresAt = Later() });
        var (missing, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{RandomAgent()}/publishing");

        (unpublished, unpublishedBody.GetProperty("code").GetString()).Should().Be((HttpStatusCode.Conflict, AgentsErrors.NotPublished));
        (early, earlyBody.GetProperty("code").GetString()).Should().Be((HttpStatusCode.Conflict, AgentsErrors.NotPublic));
        (read, settings.GetProperty("public").GetBoolean()).Should().Be((HttpStatusCode.OK, false));
        viewerSets.Should().Be(HttpStatusCode.Forbidden);
        (opened, openedBody.GetProperty("public").GetBoolean()).Should().Be((HttpStatusCode.OK, true));
        (viewerIssues, badOrigins).Should().Be((HttpStatusCode.Forbidden, HttpStatusCode.BadRequest));
        missing.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_public_routes__are_rate_limited_per_token()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("x"));
        using var visitor = Visitor(await OpenAsync(owner, agent));
        var settings = fixture.Host.App.Services.GetRequiredService<ISettings>();
        await settings.SetAsync(ApiSettings.PublicEmbedPerMinute, 3, null, Cancellation);
        try
        {
            var statuses = new List<HttpStatusCode>();
            for (var i = 0; i < 4; i++)
            {
                statuses.Add((await AgentsHost.SendAsync(visitor, HttpMethod.Get, $"api/v1/public/agents/{agent}")).Status);
            }

            statuses.Should().Equal(HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests);
        }
        finally
        {
            await settings.SetAsync(ApiSettings.PublicEmbedPerMinute, ApiSettings.PublicEmbedPerMinute.Default, null, Cancellation);
        }
    }

    private DateTimeOffset Later() => fixture.Host.App.Services.GetRequiredService<TimeProvider>().GetUtcNow().AddDays(1);

    private static string RunIdText() => SharedKernel.Ids.RunId.New().ToString();

    private static string RandomAgent() => SharedKernel.Ids.AgentId.New().ToString();

    // Opens the agent to the public and issues a token for one origin.
    private async Task<string> OpenAsync(PrismRagClient owner, string agent, bool exposeInputs = false)
    {
        var (status, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/agents/{agent}/publishing", new { @public = true, exposeInputs });
        status.Should().Be(HttpStatusCode.OK, body.ToString());
        return (await IssueAsync(owner, agent)).Token;
    }

    private async Task<(string Id, string Token)> IssueAsync(PrismRagClient owner, string agent)
    {
        var (status, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/embed-tokens", new { allowedOrigins = new[] { Origin }, expiresAt = Later() });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return (body.GetProperty("id").GetString()!, body.GetProperty("token").GetString()!);
    }

    private PrismRagClient Visitor(string token, string origin = Origin)
    {
        var client = fixture.Connect();
        client.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.Http.DefaultRequestHeaders.TryAddWithoutValidation("Origin", origin);
        return client;
    }
}
