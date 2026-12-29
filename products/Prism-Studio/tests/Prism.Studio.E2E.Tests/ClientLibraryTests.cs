using System.Net;
using System.Net.Http.Json;
using Prism.Studio.Client;
using Prism.Studio.Client.Generated.Models;
using Prism.Studio.Client.Streams;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests;

/// <summary>T12.1: the generated .NET client against the end-to-end host (design 08, section 4): a draft saved, a design published, an app set
/// live, a run streamed and resumed with the stream reader of L10, section 14, and a problem raised with Studio's code.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "E2E")]
public sealed class ClientLibraryTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static object Agent(string instructions) => new
    {
        schemaVersion = "2.0",
        kind = "agent",
        nodes = new object[] { new { id = "agent", type = "agent", config = new { instructions, model = "default" } } },
        edges = Array.Empty<object>(),
        layout = new { },
    };

    /// <summary>The host of the end-to-end tier with a scripted model, its workspace made active by the development command.</summary>
    internal static async Task<(HostProcess Host, ScriptedModelServer Model, string Owner)> StartAsync(PostgreSqlFixture postgres)
    {
        var (owner, connection) = await postgres.CreateMigratedDatabaseAsync();
        var model = await ScriptedModelServer.StartAsync();
        await HandPublishedAgentTests.PublishAsync(owner, HandPublishedAgentTests.Plan(model), "first");
        var host = HostProcess.Start(HandPublishedAgentTests.Settings(connection, model, "all"));
        try
        {
            (await host.WaitForAsync("/health/ready", TimeSpan.FromSeconds(90), Ct)).Should().Be(HttpStatusCode.OK, host.Output);
            await HandPublishedAgentTests.WaitForActiveAsync(host.Address);
        }
        catch
        {
            // A host that never became ready is not returned, so its caller cannot dispose of it: it is killed here.
            await host.DisposeAsync();
            await model.DisposeAsync();
            throw;
        }

        return (host, model, owner);
    }

    [Fact]
    public async Task The_generated_client_saves_a_draft_publishes_a_design_and_streams_and_resumes_a_run()
    {
        var (host, model, _) = await StartAsync(postgres);
        await using var _host = host;
        await using var _model = model;
        using var client = StudioClient.Create(new StudioClientOptions { BaseAddress = host.Address, ApiKey = HandPublishedAgentTests.MemberKey, Workspace = "acme" });

        // A solution and a design through the generated routes; the draft's document through the same route as JSON, which a generated type
        // holds only as an untyped node.
        var solution = await client.Workspace.Solutions.PostAsync(new SolutionBody { Slug = "support", Name = "Support" }, cancellationToken: Ct);
        solution!.Slug.Should().Be("support");
        var design = await client.Workspace.Solutions["support"].Designs.PostAsync(new DesignBody { Slug = "helper", Name = "Helper", Kind = "agent" }, cancellationToken: Ct);
        design!.Slug.Should().Be("helper");
        var draft = await client.Workspace.Solutions["support"].Designs["helper"].Draft.GetAsync(cancellationToken: Ct);
        var saved = await client.SendJsonAsync(HttpMethod.Put, client.WorkspacePath("solutions/support/designs/helper/draft"),
            new { baseHash = draft!.DocumentHash, document = Agent("Answer briefly.") }, Ct);
        var hash = saved.GetProperty("documentHash").GetString()!;
        var checklist = await client.Workspace.Solutions["support"].Designs["helper"].DraftValidate.PostAsync(new ValidateBody { BaseHash = hash }, cancellationToken: Ct);
        checklist!.Counts!.Error.Should().Be(0);

        var published = await client.Workspace.Solutions["support"].Designs.WithDesignPublish("helper").PostAsync(new PublishBody { DraftHash = hash, Notes = "From the client." }, cancellationToken: Ct);
        published!.Version!.Number.Should().Be(1);
        await client.Workspace.Apps.PostAsync(new CreateAppBody { Slug = "help", Name = "Help", Kind = "api", Design = "support/helper" }, cancellationToken: Ct);
        await client.Workspace.Apps["help"].Live.PutAsync(new SetLiveBody { Version = 1, Reason = "First version." }, cancellationToken: Ct);

        // A run streamed: the reader is left after the run's first event, and the run is followed again from that event's id to its end.
        model.Then(new ScriptedModelServer.Turn("Hello from the client library."));
        var first = new List<ServerEvent>();
        await foreach (var e in client.StreamRunAsync(() => new HttpRequestMessage(HttpMethod.Post, new Uri(client.WorkspacePath("apps/help/runs"), UriKind.Relative))
        {
            Content = JsonContent.Create(new { input = new { text = "Say hello." }, stream = true }),
        }, ct: Ct))
        {
            first.Add(e);
            if (e.Id is not null)
            {
                break;
            }
        }

        first.Should().NotBeEmpty();
        var started = first.First(e => e.Id is not null);
        started.Event.Should().Be("run.started", string.Join(", ", first.Select(e => e.Event)));
        var runId = started.Data.GetProperty("runId").GetString()!;

        var rest = new List<ServerEvent>();
        await foreach (var e in client.FollowRunAsync(runId, after: started.Id, ct: Ct))
        {
            rest.Add(e);
        }

        rest.Should().NotContain(e => e.Id == started.Id, "a resumed stream starts after the last event read");
        rest[^1].Event.Should().Be("run.completed", string.Join(", ", rest.Select(e => e.Event)) + host.Output[^Math.Min(host.Output.Length, 4000)..]);
        rest.Where(e => e.Event == "message.completed").Select(e => e.Data.GetProperty("text").GetString()).Should().Contain("Hello from the client library.");

        // A problem is raised with Studio's code, whatever the route declares.
        var missing = () => client.Workspace.Solutions["support"].Designs["nowhere"].GetAsync(cancellationToken: Ct);
        var problem = (await missing.Should().ThrowAsync<StudioApiException>()).Which;
        (problem.Status, problem.Code).Should().Be((HttpStatusCode.NotFound, "studio.not_found"));
    }
}
