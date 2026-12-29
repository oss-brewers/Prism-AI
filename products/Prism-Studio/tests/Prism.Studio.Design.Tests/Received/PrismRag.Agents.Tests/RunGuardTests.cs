using PrismRag.Abstractions.Access;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Storage;
using PrismRag.Agents.Application;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.Agents.Infrastructure;
using PrismRag.AI.Conversations;
using PrismRag.AI.Runs;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PageRequest = PrismRag.Infrastructure.Api.PageRequest;

namespace PrismRag.Agents.Tests;

/// <summary>
/// The run services as the routes do not reach them: an agent or run that is not there, work without a user, the
/// session store the agent nodes use, the largest attachment, and the retention of runs and attachments.
/// </summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class RunGuardTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    private static readonly AgentId _missing = AgentId.New();

    private static readonly RunId _noRun = RunId.New();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private WorkspaceId Team => WorkspaceId.Parse(fixture.Team);

    [Fact]
    public async Task An_agent_or_a_run_that_is_not_there__answers_not_found__and_work_without_a_user_is_refused()
    {
        var page = new PageRequest(10, null, [], new Dictionary<string, string>(), false);
        await InScopeAsync(fixture.OwnerUser, async services =>
        {
            var runs = services.GetRequiredService<AgentRuns>();
            (await runs.StartAsync(Team, _missing, new StartRunRequest(), Cancellation)).Error.Code.Should().Be(AgentsErrors.AgentNotFound);
            (await runs.ObserveAsync(_missing, _noRun, 0, Cancellation)).Error.Code.Should().Be(AgentsErrors.RunNotFound);
            (await runs.ReplyAsync(_missing, _noRun, "r", default, Cancellation)).Error.Code.Should().Be(AgentsErrors.RunNotFound);
            (await runs.CancelAsync(_missing, _noRun, Cancellation)).Error.Code.Should().Be(AgentsErrors.RunNotFound);
            (await runs.TraceAsync(_missing, _noRun, Cancellation)).Error.Code.Should().Be(AgentsErrors.RunNotFound);
            (await runs.ListAsync(_missing, null, null, null, null, page, Cancellation)).Error.Code.Should().Be(AgentsErrors.AgentNotFound);
            (await runs.DebugAsync(Team, _missing, "n", new DebugNodeRequest(), Cancellation)).Error.Code.Should().Be(AgentsErrors.AgentNotFound);
            await runs.RecordAsync(_noRun, Cancellation);
            (await services.GetRequiredService<Sessions>().CreateAsync(Team, _missing, new CreateSessionRequest(), Cancellation)).Error.Code.Should().Be(AgentsErrors.AgentNotFound);
            (await services.GetRequiredService<Attachments>().UploadAsync(Team, _missing, "a.txt", null, new MemoryStream(), Cancellation)).Error.Code.Should().Be(AgentsErrors.AgentNotFound);
        });

        await InScopeAsync(user: null, async services =>
        {
            (await services.GetRequiredService<AgentRuns>().StartAsync(Team, _missing, new StartRunRequest(), Cancellation)).Error.Code.Should().Be(PermissionErrorCodes.Forbidden);
            (await services.GetRequiredService<Sessions>().CreateAsync(Team, _missing, new CreateSessionRequest(), Cancellation)).Error.Code.Should().Be(PermissionErrorCodes.Forbidden);
            (await services.GetRequiredService<Attachments>().UploadAsync(Team, _missing, "a.txt", null, new MemoryStream(), Cancellation)).Error.Code.Should().Be(PermissionErrorCodes.Forbidden);
        });
    }

    [Fact]
    public async Task A_member_lists_the_runs_of_their_own_session__and_none_of_anothers()
    {
        using var owner = await fixture.OwnerAsync();
        using var viewer = await fixture.MemberAsync("viewer");
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("hi"), sharing: "workspace");
        var mine = await AgentsHost.StreamAsync(viewer, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "a" });
        var theirs = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "b" });

        var (_, own, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Get, $"api/v1/agents/{agent}/runs?session={mine.Session}");
        var (_, foreign, _) = await AgentsHost.SendAsync(viewer, HttpMethod.Get, $"api/v1/agents/{agent}/runs?session={theirs.Session}");
        var (_, bySession, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs?session={theirs.Session}&from=2000-01-01T00:00:00Z&to=2999-01-01T00:00:00Z");

        own.GetProperty("items").EnumerateArray().Select(run => run.GetProperty("id").GetString()).Should().Equal(mine.Run);
        foreign.GetProperty("items").GetArrayLength().Should().Be(0);
        bySession.GetProperty("items").EnumerateArray().Select(run => run.GetProperty("id").GetString()).Should().Equal(theirs.Run);
    }

    [Fact]
    public async Task The_session_store_reads_a_sessions_history__and_keeps_the_state_of_each_agent_node()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("answer"));
        var run = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "question" });
        var session = Guid.Parse(run.Session!);

        await InScopeAsync(fixture.OwnerUser, async services =>
        {
            var store = services.GetRequiredService<IAgentSessionStore>();
            (await store.ReadHistoryAsync(session, Cancellation)).Select(message => $"{message.Role}:{message.Content}").Should().Equal("user:question", "assistant:answer");
            (await store.GetStateAsync(session, "agent", Cancellation)).Should().BeNull();
            await store.SaveStateAsync(session, "agent", JsonSerializer.SerializeToElement(new { thread = 1 }), Cancellation);
            await store.SaveStateAsync(Guid.Empty, "agent", JsonSerializer.SerializeToElement(new { thread = 2 }), Cancellation);
            (await store.GetStateAsync(session, "agent", Cancellation))!.Value.GetProperty("thread").GetInt32().Should().Be(1);
            (await store.GetStateAsync(Guid.Empty, "agent", Cancellation)).Should().BeNull();
        });
    }

    // D-R1-27: the consumer of agents.run_completed records a run in a transaction and then saves its inbox record on the
    // same context. When another replica recorded the run between its check and its insert, the failed insert stayed in
    // the change tracker, and the inbox's save repeated it and failed on ix_session_messages_run_id_role.
    [Fact]
    public async Task A_run_another_replica_records_meanwhile__is_not_written_again_by_a_later_save_of_the_same_context()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("answer"));
        var session = Guid.Parse((await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "q" })).Session!);
        var run = RunId.New();

        await InScopeAsync(fixture.OwnerUser, async services =>
        {
            var context = services.GetRequiredService<AgentsDbContext>();
            var queries = new RacedRunQueries(run, session, async () =>
            {
                await using var replica = fixture.Host.App.Services.CreateAsyncScope();
                var other = replica.ServiceProvider.GetRequiredService<AgentsDbContext>();
                var found = await other.Sessions.SingleAsync(candidate => candidate.Id == session, Cancellation);
                other.Messages.Add(found.Message(IdFactory.System.NewGuid(), SessionMessage.Assistant, "recorded first", run, [], TimeProvider.System.GetUtcNow()));
                await other.SaveChangesAsync(Cancellation);
            });
            var runs = new AgentRuns(
                context, services.GetRequiredService<IWorkspaceContext>(), services.GetRequiredService<IPermissionService>(), services.GetRequiredService<IWorkflowRunService>(),
                queries, services.GetRequiredService<DebugCanvases>(), services.GetRequiredService<IOptions<AgentsOptions>>(), TimeProvider.System);

            await using var transaction = await context.Database.BeginTransactionAsync(Cancellation);
            await runs.RecordAsync(run, Cancellation);
            var later = async () => await context.SaveChangesAsync(Cancellation);
            await later.Should().NotThrowAsync("the failed insert left the change tracker");
            await transaction.CommitAsync(Cancellation);

            queries.Raced.Should().BeTrue();
            (await context.Messages.Where(message => message.RunId == run).Select(message => message.Content).ToListAsync(Cancellation)).Should().Equal("recorded first");
        });
    }

    [Fact]
    public async Task An_attachment_larger_than_the_largest_is_refused__and_its_file_is_not_kept()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = AgentId.Parse(await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("x")));

        await InScopeAsync(fixture.OwnerUser, async services =>
        {
            var attachments = new Attachments(
                services.GetRequiredService<AgentsDbContext>(), services.GetRequiredService<IWorkspaceContext>(), services.GetRequiredService<IBlobStore>(), services,
                Options.Create(new AgentsOptions { MaximumAttachmentBytes = 4 }), TimeProvider.System);
            var refused = await attachments.UploadAsync(Team, agent, "big.txt", "text/plain", new MemoryStream(Encoding.UTF8.GetBytes("too long")), Cancellation);
            var blank = await attachments.UploadAsync(Team, agent, " ", "text/plain", new MemoryStream(), Cancellation);

            refused.Error.Kind.Should().Be(ErrorKind.PayloadTooLarge);
            blank.Error.Code.Should().Be(SharedKernel.ValidationError.DefaultCode);
            (await services.GetRequiredService<AgentsDbContext>().Attachments.CountAsync(attachment => attachment.Name == "big.txt", Cancellation)).Should().Be(0);
        });
    }

    [Fact]
    public async Task Retention_removes_the_runs_that_ended_before_it__and_the_attachments_no_run_took_that_expired()
    {
        using var owner = await fixture.OwnerAsync();
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("old"));
        var run = await AgentsHost.StreamAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "q" });
        await AgentsHost.UntilStatusAsync(owner, agent, run.Run!, "succeeded");
        using var content = new StringContent("left behind", Encoding.UTF8, "text/plain");
        using var uploaded = await owner.Http.PostAsync(new Uri($"api/v1/agents/{agent}/attachments?name=left.txt", UriKind.Relative), content, Cancellation);
        var attachment = JsonElement.Parse(await uploaded.Content.ReadAsStringAsync(Cancellation)).GetProperty("id").GetGuid();
        await Eventually(async () => (await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{run.Run}")).Body.GetProperty("finishedAt").ValueKind == JsonValueKind.String);
        await InScopeAsync(fixture.OwnerUser, async services =>
        {
            await services.GetRequiredService<AgentsDbContext>().Database.ExecuteSqlAsync($"UPDATE attachments SET expires_at = now() - interval '1 day' WHERE id = {attachment}", Cancellation);
        });

        var scopes = fixture.Host.App.Services.GetRequiredService<IServiceScopeFactory>();
        var system = fixture.Host.App.Services.GetRequiredService<SystemScope>();
        var purger = new AgentRunHistoryPurger(scopes, system);
        var after = TimeProvider.System.GetUtcNow().AddSeconds(1);
        (await purger.WorkspacesWithDataBeforeAsync(after, Cancellation)).Should().Contain(Team);
        int runs;
        using (WorkspaceScope.Begin(Team))
        {
            runs = await purger.PurgeAsync(Team, after, Cancellation);
        }

        var job = new RunHistoryRetentionJob(
            scopes, system, Options.Create(new AgentsOptions()), TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<RunHistoryRetentionJob>.Instance);
        var attachments = await job.SweepAsync(Cancellation);
        var (runGone, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{run.Run}");
        var (attachmentGone, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/attachments/{attachment}");

        runs.Should().BeGreaterThanOrEqualTo(1);
        attachments.Should().BeGreaterThanOrEqualTo(1);
        runGone.Should().Be(System.Net.HttpStatusCode.NotFound);
        attachmentGone.Should().Be(System.Net.HttpStatusCode.NotFound);
        await job.StartAsync(Cancellation);
        await job.StopAsync(Cancellation);
    }

    private async Task InScopeAsync(UserId? user, Func<IServiceProvider, Task> work)
    {
        using (WorkspaceScope.Begin(Team, user, user is null ? null : WorkspaceRole.Owner))
        {
            await using var scope = fixture.Host.App.Services.CreateAsyncScope();
            await work(scope.ServiceProvider);
        }
    }

    private static async Task Eventually(Func<Task<bool>> condition)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!await condition())
        {
            waited.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
            await Task.Delay(100, Cancellation);
        }
    }
}

/// <summary>
/// A finished run of a session as the run service would read it, whose transcript is read after another replica, played
/// by <paramref name="raced"/>, recorded it.
/// </summary>
internal sealed class RacedRunQueries(RunId run, Guid session, Func<Task> raced) : IRunQueries
{
    public bool Raced { get; private set; }

    public Task<RunSummary?> GetAsync(RunId requested, CancellationToken cancellationToken) =>
        Task.FromResult<RunSummary?>(new RunSummary(run, PrismRag.Abstractions.Agents.RunKind.Agent, "agent", "hash", session, RunStatus.Succeeded, null, JsonSerializer.SerializeToElement(new { }), null, null, null, 1, TimeProvider.System.GetUtcNow(), null, TimeProvider.System.GetUtcNow()));

    public async Task<RunTranscript> TranscriptAsync(RunId requested, CancellationToken cancellationToken)
    {
        await raced();
        Raced = true;
        return new RunTranscript("recorded second", new Dictionary<string, JsonElement>());
    }

    public Task<IReadOnlyList<RunSummary>> ListAsync(RunFilter filter, int offset, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<RunTraceEntry>> TraceAsync(RunId requested, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<RunId>> DeleteFinishedAsync(PrismRag.Abstractions.Agents.RunKind kind, DateTimeOffset before, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<IReadOnlyList<RunId>> DeleteFinishedOfWorkspaceAsync(PrismRag.Abstractions.Agents.RunKind kind, DateTimeOffset before, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<int> CountActiveAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
}
