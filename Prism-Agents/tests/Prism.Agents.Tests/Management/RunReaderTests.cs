using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Events;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Management.Callers;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Management;

/// <summary>WP-1.13: reading runs through <see cref="IRunReader"/> (design 04, section 11; AGT-13): one run, a list in keyset pages with its
/// filters, the result, the steps, the tool calls and the events; a run of another tenant is not found, and the answer does not differ from
/// one for a run that does not exist; a caller without <c>runs.read_content</c> reads the metadata without the content.</summary>
[Trait("Category", "Component")]
public sealed class RunReaderTests
{
    [Fact]
    public async Task Get_list_and_page()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.Authorizing());
        var started = new List<RunId>();
        for (var i = 0; i < 5; i++)
        {
            started.Add((await rig.Host.Runner.StartAsync(Request($"Question {i}"), Ct)).Id);
            rig.Host.Time.Advance(TimeSpan.FromSeconds(1));
        }

        var reader = rig.Host.Reader();
        var caller = With(Permissions.RunsRead);
        var pages = new List<Page<RunRecord>>();
        string? cursor = null;
        do
        {
            var page = await reader.ListAsync(caller, new RunQuery { Limit = 2, Cursor = cursor }, Ct);
            pages.Add(page);
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        pages.Select(p => p.Items.Count).Should().Equal(2, 2, 1);
        pages.SelectMany(p => p.Items).Select(r => r.Id).Should().Equal(Enumerable.Reverse(started), "newest first, each run once");
        var one = await reader.GetAsync(caller, started[2], Ct);
        (one!.Id, one.AgentName, one.Status).Should().Be((started[2], "support", RunStatus.Pending));
    }

    [Fact]
    public async Task A_page_holds_from_one_to_two_hundred_runs()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.Authorizing());

        var list = async () => await rig.Host.Reader().ListAsync(With(Permissions.RunsRead), new RunQuery { Limit = 201 }, Ct);

        await list.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task Filters_by_session_status_and_time()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.Authorizing());
        var session = SessionId.New(TimeProvider.System);
        var first = await rig.Host.Runner.StartAsync(Request() with { Session = session }, Ct);

        // One run at a time advances a session (WP-5.1): the first has ended before the second continues the session.
        await rig.Runs.ProjectAsync(first.Tenant, first.Id, new RunProjection { Status = RunStatus.Completed, Sequence = 1, At = rig.Host.Time.GetUtcNow() }, Ct);
        rig.Host.Time.Advance(TimeSpan.FromMinutes(1));
        var cut = rig.Host.Time.GetUtcNow();
        var second = await rig.Host.Runner.StartAsync(Request() with { Session = session }, Ct);
        var elsewhere = await rig.Host.Runner.StartAsync(Request(), Ct);
        await rig.Runs.ProjectAsync(second.Tenant, second.Id, new RunProjection { Status = RunStatus.Running, Sequence = 1, At = cut }, Ct);
        var reader = rig.Host.Reader();
        var caller = With(Permissions.RunsRead);

        async Task<IEnumerable<RunId>> Ids(RunQuery query) => (await reader.ListAsync(caller, query, Ct)).Items.Select(r => r.Id);

        (await Ids(new RunQuery { Session = session })).Should().BeEquivalentTo([first.Id, second.Id]);
        (await Ids(new RunQuery { Status = RunStatus.Running })).Should().Equal(second.Id);
        (await Ids(new RunQuery { Status = RunStatus.Pending })).Should().Equal(elsewhere.Id);
        (await Ids(new RunQuery { Status = RunStatus.Completed })).Should().Equal(first.Id);
        (await Ids(new RunQuery { CreatedFrom = cut })).Should().BeEquivalentTo([second.Id, elsewhere.Id]);
        (await Ids(new RunQuery { CreatedBefore = cut })).Should().Equal(first.Id);
        (await Ids(new RunQuery { Agent = "nobody" })).Should().BeEmpty();
    }

    [Fact]
    public async Task Another_tenants_run_is_not_found_and_the_answer_does_not_differ_from_one_that_does_not_exist()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.Authorizing());
        var theirs = await rig.Host.CreateRunAsync(OtherTenant);
        var missing = RunId.New(TimeProvider.System);
        var reader = rig.Host.Reader();
        var caller = With(Permissions.RunsRead, Permissions.RunsReadContent);
        var powerless = With();

        (await reader.GetAsync(caller, theirs.Id, Ct)).Should().BeNull();
        (await reader.GetAsync(powerless, theirs.Id, Ct)).Should().BeNull("not found comes before forbidden");
        (await reader.GetResultAsync(caller, theirs.Id, Ct)).Should().BeNull();
        var theirsSteps = await Refusal(() => reader.ReadStepsAsync(caller, theirs.Id, Ct).AsTask());
        var missingSteps = await Refusal(() => reader.ReadStepsAsync(caller, missing, Ct).AsTask());
        var theirsEvents = await Refusal(() => reader.ReadEventsAsync(powerless, theirs.Id, 0, false, Ct).CollectAsync());
        var theirsCalls = await Refusal(() => reader.ReadToolCallsAsync(caller, theirs.Id, Ct).AsTask());

        new[] { theirsSteps, theirsEvents, theirsCalls }.Should().OnlyContain(e => e.Error.Code == AgentErrorCodes.RunNotFound);
        theirsSteps.Message.Replace(theirs.Id.Value, "X", StringComparison.Ordinal).Should().Be(missingSteps.Message.Replace(missing.Value, "X", StringComparison.Ordinal));
        (await reader.ListAsync(caller, new RunQuery(), Ct)).Items.Should().NotContain(r => r.Id == theirs.Id);
        (await reader.GetAsync(Of(OtherTenant, Permissions.RunsRead), theirs.Id, Ct))!.Id.Should().Be(theirs.Id, "its own tenant reads it");
    }

    [Fact]
    public async Task Metadata_without_content_when_the_caller_lacks_the_content_permission()
    {
        await using var rig = await RigAsync([Find("42").WithUsage(100, 10), new ScriptedResponse { Text = "It shipped on Monday.", ChunkSize = 4 }],
            host: h => h.Authorizing(), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        await handle.WaitAsync(Ct);
        var reader = rig.Host.Reader();
        var metadata = With(Permissions.RunsRead);
        var content = With(Permissions.RunsRead, Permissions.RunsReadContent);

        var bare = await reader.GetAsync(metadata, handle.Id, Ct);
        var full = await reader.GetAsync(content, handle.Id, Ct);
        (bare!.Status, bare.StepCount, bare.Output).Should().Be((RunStatus.Completed, 2, (string?)null));
        (full!.Output, full.InputTokens).Should().Be(("It shipped on Monday.", bare.InputTokens), "the usage is metadata");

        var bareResult = await reader.GetResultAsync(metadata, handle.Id, Ct);
        var fullResult = await reader.GetResultAsync(content, handle.Id, Ct);
        (bareResult!.Output, bareResult.Messages.Count, bareResult.Usage.InputTokens).Should().Be(((string?)null, 0, bare.InputTokens));
        (fullResult!.Output, fullResult.Messages.Count).Should().Be(("It shipped on Monday.", 3));

        var bareCalls = await reader.ReadToolCallsAsync(metadata, handle.Id, Ct);
        var fullCalls = await reader.ReadToolCallsAsync(content, handle.Id, Ct);
        bareCalls.Should().ContainSingle().Which.Should().Match<ToolCallView>(c =>
            c.Tool == "find_order" && c.Arguments.ValueKind == JsonValueKind.Null && c.Result == null && c.ArgumentsSha256 == fullCalls[0].ArgumentsSha256);
        fullCalls[0].Arguments.GetProperty("number").GetString().Should().Be("42");
        fullCalls[0].Result.Should().NotBeNull();

        var bareSteps = await reader.ReadStepsAsync(metadata, handle.Id, Ct);
        var fullSteps = await reader.ReadStepsAsync(content, handle.Id, Ct);
        bareSteps.Select(s => s.Index).Should().Equal(0, 1);
        bareSteps.Should().OnlyContain(s => s.Response.Response.ValueKind == JsonValueKind.Null && s.ResponseSha256.Length > 0);
        fullSteps.Should().OnlyContain(s => s.Response.Response.ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task Deltas_are_content_and_reach_only_a_caller_with_the_content_permission()
    {
        await using var rig = await RigAsync([new ScriptedResponse { Text = "It shipped on Monday.", ChunkSize = 4 }], host: h => h.Authorizing(), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        var reader = rig.Host.Reader();
        var content = reader.ReadEventsAsync(With(Permissions.RunsRead, Permissions.RunsReadContent), handle.Id, 0, follow: true, Ct).CollectAsync();
        var metadata = reader.ReadEventsAsync(With(Permissions.RunsRead), handle.Id, 0, follow: true, Ct).CollectAsync();

        var (full, bare) = (await content, await metadata);

        bare.Should().NotContain(e => e is ContentDeltaEvent || e is ReasoningDeltaEvent);
        bare.Select(e => e.Id).Should().Equal(full.Where(e => !e.IsTransient).Select(e => e.Id), "the stored events are metadata");
        bare[^1].Should().BeOfType<RunEndedEvent>();
        (await reader.ReadEventsAsync(With(Permissions.RunsRead), handle.Id, bare[^2].Sequence, follow: false, Ct).CollectAsync())
            .Should().ContainSingle().Which.Should().BeOfType<RunEndedEvent>("a reader resumes after the last sequence it has");
    }

    [Fact]
    public async Task Each_read_is_refused_without_runs_read_and_the_refusal_is_audited()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.Authorizing());
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        var reader = rig.Host.Reader();
        var caller = With(Permissions.RunsReadContent);

        var refusals = new List<Func<Task>>
        {
            () => reader.GetAsync(caller, handle.Id, Ct).AsTask(),
            () => reader.ListAsync(caller, new RunQuery(), Ct).AsTask(),
            () => reader.GetResultAsync(caller, handle.Id, Ct).AsTask(),
            () => reader.ReadStepsAsync(caller, handle.Id, Ct).AsTask(),
            () => reader.ReadToolCallsAsync(caller, handle.Id, Ct).AsTask(),
            () => reader.ReadEventsAsync(caller, handle.Id, 0, false, Ct).CollectAsync(),
        };
        foreach (var read in refusals)
        {
            (await read.Should().ThrowAsync<PermissionDeniedException>()).Which.Permission.Should().Be(Permissions.RunsRead);
        }

        var audit = await rig.Host.AuditAsync();
        audit.Where(a => a.Action == "authorization.refused").Should().HaveCount(6)
            .And.OnlyContain(a => a.Outcome == "denied" && a.ActorId == "user:ana" && a.Details["permission"] == Permissions.RunsRead);
        audit.Count(a => a.TargetKind == "run" && a.TargetId == handle.Id.Value).Should().Be(5, "the list targets the tenant");
    }

    [Fact]
    public async Task An_authorizer_that_throws_refuses()
    {
        var authorizer = new ClaimsAuthorizer { Throws = true };
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.Authorizing(authorizer));
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);

        var read = async () => await rig.Host.Reader().GetAsync(Operator, handle.Id, Ct);

        await read.Should().ThrowAsync<PermissionDeniedException>();
    }

    [Fact]
    public async Task With_no_authorizer_of_the_hosts_nothing_is_granted()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);

        var read = async () => await rig.Host.Reader().GetAsync(Operator, handle.Id, Ct);
        var cancel = async () => await rig.Host.Control().CancelAsync(Operator, handle.Id, null, Ct);

        await read.Should().ThrowAsync<PermissionDeniedException>();
        await cancel.Should().ThrowAsync<PermissionDeniedException>();
    }

    [Fact]
    public async Task A_caller_whose_tenant_cannot_be_resolved_is_refused()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")],
            host: h => h.Authorizing().WithServices(s => s.AddSingleton(TenantResolvers.From(_ => null))));

        var read = async () => await rig.Host.Reader().ListAsync(Operator, new RunQuery(), Ct);

        (await read.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.TenantUnresolved);
    }

    [Fact]
    public async Task A_result_of_a_run_that_has_not_ended_is_refused()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.Authorizing());
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);

        var read = async () => await rig.Host.Reader().GetResultAsync(Operator, handle.Id, Ct);

        (await read.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotEnded);
    }

    private static async Task<AgentException> Refusal(Func<Task> read) => (await read.Should().ThrowAsync<AgentException>()).Which;
}
