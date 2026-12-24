using AwesomeAssertions;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Xunit;

namespace Prism.Agents.Conformance.Stores;

/// <summary><c>TCK-STORE</c> for <see cref="IRunStore"/> (design 03, section 6): creation and idempotency, the tenant on every read, the quota on
/// concurrent runs under contention, stable paging, filters and the forward-only projection.</summary>
/// <typeparam name="TFixture">The adapter's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
[Trait("Category", "Conformance")]
public abstract class RunStoreConformanceTests<TFixture>(TFixture fixture) : StoreConformanceTests<TFixture>(fixture)
    where TFixture : IStoreFixture
{
    /// <summary>A created run is read back as it was created, pending, with its session and input.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_created_run_is_read_back_with_its_session_and_input()
    {
        var stores = await StoresAsync();
        var run = NewRun(key: "start-1");
        var created = await CreatedAsync(stores, Tenants.First, run);
        var read = await stores.Runs.GetAsync(Tenants.First, run.Id, Ct);
        read.Should().BeEquivalentTo(created);
        read!.Status.Should().Be(RunStatus.Pending);
        (read.Tenant, read.RootRun, read.Session, read.AgentName, read.NextStep, read.IdempotencyKey).Should().Be((Tenants.First, run.Id, run.Session, "support", 0, "start-1"));
        var session = await stores.Sessions.GetAsync(Tenants.First, run.Session, Ct);
        session!.NextSeq.Should().Be(1, "the input is appended to the session in the same transaction");
        var messages = await stores.Sessions.ReadMessagesAsync(Tenants.First, run.Session, MessageRange.All, Ct).ToListAsync(Ct);
        messages.Should().ContainSingle().Which.Run.Should().Be(run.Id);
    }

    /// <summary>A read with another tenant's identifier finds nothing.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_read_with_another_tenants_identifier_finds_nothing()
    {
        var stores = await StoresAsync();
        var run = NewRun(key: "start-1");
        await CreatedAsync(stores, Tenants.First, run);
        (await stores.Runs.GetAsync(Tenants.Second, run.Id, Ct)).Should().BeNull();
        (await stores.Runs.FindByIdempotencyKeyAsync(Tenants.Second, "start-1", Ct)).Should().BeNull();
        (await stores.Runs.ListAsync(Tenants.Second, new RunQuery(), Ct)).Items.Should().BeEmpty();
        (await stores.Sessions.GetAsync(Tenants.Second, run.Session, Ct)).Should().BeNull();
    }

    /// <summary>A second create with the same run returns the first and creates nothing.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_second_create_with_the_same_run_returns_the_first()
    {
        var stores = await StoresAsync();
        var run = NewRun();
        var first = await CreatedAsync(stores, Tenants.First, run);
        var second = await stores.Runs.CreateAsync(Tenants.First, run with { CreatedAt = Next() }, Ct);
        second.Outcome.Should().Be(RunAdmissionOutcome.Existing);
        second.Run.Should().BeEquivalentTo(first);
        (await stores.Runs.ListAsync(Tenants.First, new RunQuery(), Ct)).Items.Should().ContainSingle();
    }

    /// <summary>The idempotency key returns the first run for the same request, and is refused for another.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task The_idempotency_key_returns_the_first_run_and_refuses_another_request()
    {
        var stores = await StoresAsync();
        var first = await CreatedAsync(stores, Tenants.First, NewRun(key: "k"));
        var again = await stores.Runs.CreateAsync(Tenants.First, NewRun(key: "k"), Ct);
        again.Outcome.Should().Be(RunAdmissionOutcome.Existing);
        again.Run!.Id.Should().Be(first.Id);
        var other = await stores.Runs.CreateAsync(Tenants.First, NewRun(key: "k", hash: "request-2"), Ct);
        other.Outcome.Should().Be(RunAdmissionOutcome.IdempotencyConflict);
        (await stores.Runs.ListAsync(Tenants.First, new RunQuery(), Ct)).Items.Should().ContainSingle();
        (await stores.Runs.FindByIdempotencyKeyAsync(Tenants.First, "k", Ct))!.Id.Should().Be(first.Id);
    }

    /// <summary>The idempotency key is unique per tenant, not across tenants.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task The_idempotency_key_is_unique_per_tenant()
    {
        var stores = await StoresAsync();
        var first = await CreatedAsync(stores, Tenants.First, NewRun(key: "k"));
        var second = await CreatedAsync(stores, Tenants.Second, NewRun(key: "k"));
        second.Id.Should().NotBe(first.Id);
    }

    /// <summary>Concurrent creates with one key create one run.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Concurrent_creates_with_one_key_create_one_run()
    {
        var stores = await StoresAsync();
        var attempts = Enumerable.Range(0, 16).Select(_ => NewRun(key: "same")).ToList();
        var results = await Task.WhenAll(attempts.Select(r => Task.Run(async () => await stores.Runs.CreateAsync(Tenants.First, r, Ct), Ct)));
        results.Count(r => r.Outcome == RunAdmissionOutcome.Created).Should().Be(1);
        results.Select(r => r.Run!.Id).Distinct().Should().ContainSingle();
        (await stores.Runs.ListAsync(Tenants.First, new RunQuery(), Ct)).Items.Should().ContainSingle();
    }

    /// <summary>A run that asks for its session alone is not created while another run of the session has not ended (design 07, section 2): the
    /// outcome is <see cref="RunAdmissionOutcome.SessionBusy"/> with the run that holds it, and nothing is written; a retried create of the run
    /// that holds it returns it; a run that does not ask is created; and once the holder has ended the session takes a new run.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_run_that_asks_for_its_session_alone_is_not_created_while_another_run_of_the_session_has_not_ended()
    {
        var stores = await StoresAsync();
        var session = new SessionId(Guid.NewGuid().ToString("N"));
        var first = await CreatedAsync(stores, Tenants.First, NewRun(session: session) with { ExclusiveSession = true });
        var waiting = NewRun(session: session) with { ExclusiveSession = true };
        await stores.Runs.ProjectAsync(Tenants.First, first.Id, new RunProjection { Status = RunStatus.WaitingForApproval, Sequence = 1, At = Next() }, Ct);

        var busy = await stores.Runs.CreateAsync(Tenants.First, waiting, Ct);

        (busy.Outcome, busy.Run?.Id).Should().Be((RunAdmissionOutcome.SessionBusy, first.Id), "a parked run still holds its session");
        (await stores.Runs.GetAsync(Tenants.First, waiting.Id, Ct)).Should().BeNull("a refused create writes nothing");
        (await stores.Sessions.ReadMessagesAsync(Tenants.First, session, MessageRange.All, Ct).ToListAsync(Ct)).Should().ContainSingle("the refused run's input is not appended");
        (await stores.Runs.CreateAsync(Tenants.First, NewRun(session: session) with { Id = first.Id, ExclusiveSession = true }, Ct)).Outcome
            .Should().Be(RunAdmissionOutcome.Existing, "a retried create of the holder returns it");
        (await stores.Runs.CreateAsync(Tenants.Second, NewRun(session: session) with { ExclusiveSession = true }, Ct)).Outcome
            .Should().Be(RunAdmissionOutcome.Created, "another tenant's session of the same name is its own");
        await stores.Runs.ProjectAsync(Tenants.First, first.Id, new RunProjection { Status = RunStatus.Completed, Sequence = 2, At = Next() }, Ct);
        (await stores.Runs.CreateAsync(Tenants.First, waiting, Ct)).Outcome.Should().Be(RunAdmissionOutcome.Created, "the session is free once its run has ended");
        (await stores.Runs.CreateAsync(Tenants.First, NewRun(session: session), Ct)).Outcome.Should().Be(RunAdmissionOutcome.Created, "a run that does not ask is not checked");
    }

    /// <summary>Of many runs started on one session at once, each asking for it alone, one alone is created, and the others are refused with the
    /// run that holds it, a session that does not exist yet included: the check is in the transaction that creates the run.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Of_many_runs_started_on_one_session_at_once_one_alone_is_created()
    {
        var stores = await StoresAsync();
        foreach (var existing in new[] { false, true })
        {
            var session = new SessionId(Guid.NewGuid().ToString("N"));
            if (existing)
            {
                var before = await CreatedAsync(stores, Tenants.First, NewRun(session: session));
                await stores.Runs.ProjectAsync(Tenants.First, before.Id, new RunProjection { Status = RunStatus.Completed, Sequence = 1, At = Next() }, Ct);
            }

            var attempts = Enumerable.Range(0, 16).Select(_ => NewRun(session: session) with { ExclusiveSession = true }).ToList();
            var results = await Task.WhenAll(attempts.Select(r => Task.Run(async () => await stores.Runs.CreateAsync(Tenants.First, r, Ct), Ct)));

            var created = results.Should().ContainSingle(r => r.Outcome == RunAdmissionOutcome.Created, "the session {0} existed: {1}", session, existing).Subject.Run!;
            results.Where(r => r.Outcome != RunAdmissionOutcome.Created).Should().HaveCount(15)
                .And.OnlyContain(r => r.Outcome == RunAdmissionOutcome.SessionBusy && r.Run!.Id == created.Id);
            (await stores.Runs.ListAsync(Tenants.First, new RunQuery { Session = session }, Ct)).Items.Where(r => !r.IsTerminal).Should().ContainSingle();
            (await stores.Sessions.ReadMessagesAsync(Tenants.First, session, MessageRange.All, Ct).ToListAsync(Ct)).Should().HaveCount(existing ? 2 : 1, "only the created run's input is appended");
        }
    }

    /// <summary>The quota on concurrent runs holds under contention, and a refused create writes nothing.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task The_concurrent_run_quota_holds_under_contention()
    {
        var stores = await StoresAsync();
        var attempts = Enumerable.Range(0, 20).Select(_ => NewRun(limit: 3)).ToList();
        var results = await Task.WhenAll(attempts.Select(r => Task.Run(async () => await stores.Runs.CreateAsync(Tenants.First, r, Ct), Ct)));
        results.Count(r => r.Outcome == RunAdmissionOutcome.Created).Should().Be(3);
        results.Where(r => r.Outcome == RunAdmissionOutcome.QuotaExceeded).Should().HaveCount(17).And.OnlyContain(r => r.Run == null && r.ActiveRuns == 3);
        (await stores.Runs.ListAsync(Tenants.First, new RunQuery(), Ct)).Items.Should().HaveCount(3);
        foreach (var run in attempts.Where(a => results.All(r => r.Run?.Id != a.Id)))
        {
            (await stores.Sessions.GetAsync(Tenants.First, run.Session, Ct)).Should().BeNull("a refused create writes nothing");
        }

        (await stores.Runs.CreateAsync(Tenants.Second, NewRun(limit: 3), Ct)).Outcome.Should().Be(RunAdmissionOutcome.Created, "another tenant's quota is its own");
    }

    /// <summary>A run that has ended frees its slot of the quota.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_run_that_has_ended_frees_its_slot()
    {
        var stores = await StoresAsync();
        var first = await CreatedAsync(stores, Tenants.First, NewRun(limit: 1));
        (await stores.Runs.CreateAsync(Tenants.First, NewRun(limit: 1), Ct)).Outcome.Should().Be(RunAdmissionOutcome.QuotaExceeded);
        await stores.Runs.ProjectAsync(Tenants.First, first.Id, new RunProjection { Status = RunStatus.Completed, Sequence = 1, At = Next() }, Ct);
        (await stores.Runs.CreateAsync(Tenants.First, NewRun(limit: 1), Ct)).Outcome.Should().Be(RunAdmissionOutcome.Created);
    }

    /// <summary>A parked or suspended run holds no slot, and its resumption is not refused although the tenant is at its limit: the quota bounds
    /// admission, not resumption (design 09, section 3; WP-3.4).</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_parked_run_holds_no_slot_and_its_resumption_is_not_refused()
    {
        var stores = await StoresAsync();
        var first = await CreatedAsync(stores, Tenants.First, NewRun(limit: 1));
        await stores.Runs.ProjectAsync(Tenants.First, first.Id, new RunProjection { Status = RunStatus.Running, Sequence = 1, At = Next() }, Ct);
        await stores.Runs.ProjectAsync(Tenants.First, first.Id, new RunProjection { Status = RunStatus.WaitingForApproval, Sequence = 2, At = Next() }, Ct);
        var second = await stores.Runs.CreateAsync(Tenants.First, NewRun(limit: 1), Ct);
        second.Outcome.Should().Be(RunAdmissionOutcome.Created, "a parked run holds nothing");

        (await stores.Runs.ProjectAsync(Tenants.First, first.Id, new RunProjection { Status = RunStatus.Running, Sequence = 3, At = Next() }, Ct)).Should().BeTrue();
        var third = await stores.Runs.CreateAsync(Tenants.First, NewRun(limit: 2), Ct);
        (third.Outcome, third.ActiveRuns).Should().Be((RunAdmissionOutcome.QuotaExceeded, 2), "the resumed run counts again, unrefused");

        await stores.Runs.ProjectAsync(Tenants.First, second.Run!.Id, new RunProjection { Status = RunStatus.Suspended, Sequence = 1, At = Next() }, Ct);
        (await stores.Runs.CreateAsync(Tenants.First, NewRun(limit: 2), Ct)).Outcome.Should().Be(RunAdmissionOutcome.Created, "a suspended run holds nothing");
    }

    /// <summary>A child run takes no slot: it counts with its root (design 09, section 3; WP-3.4).</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_child_run_takes_no_slot()
    {
        var stores = await StoresAsync();
        var root = await CreatedAsync(stores, Tenants.First, NewRun(limit: 1));

        var child = await stores.Runs.CreateAsync(Tenants.First, NewRun(limit: 1) with { ParentRun = root.Id, RootRun = root.Id, ParentCallId = "c1", Depth = 1 }, Ct);
        await stores.Runs.ProjectAsync(Tenants.First, child.Run!.Id, new RunProjection { Status = RunStatus.Completed, Sequence = 1, At = Next() }, Ct);

        child.Outcome.Should().Be(RunAdmissionOutcome.Created);
        (await stores.Runs.CreateAsync(Tenants.First, NewRun(limit: 1), Ct)).Outcome.Should().Be(RunAdmissionOutcome.QuotaExceeded, "the child's end freed nothing it held");
    }

    /// <summary>A child is created only while its root's tree is at the version that its reservation was computed at, and the root's tree moves
    /// on with it: of two children created at once at one version, one is created and the other finds the tree changed and writes nothing
    /// (ORC-4; WP-7.1).</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_child_is_created_only_at_the_tree_version_its_reservation_read()
    {
        var stores = await StoresAsync();
        var root = await CreatedAsync(stores, Tenants.First, NewRun());
        root.TreeVersion.Should().Be(0);
        NewRun Child(string call) => NewRun() with { ParentRun = root.Id, RootRun = root.Id, ParentCallId = call, Depth = 1, ExpectedTreeVersion = 0 };

        var attempts = new[] { Child("c1"), Child("c2"), Child("c3"), Child("c4") };
        var results = await Task.WhenAll(attempts.Select(c => Task.Run(async () => await stores.Runs.CreateAsync(Tenants.First, c, Ct), Ct)));

        results.Count(r => r.Outcome == RunAdmissionOutcome.Created).Should().Be(1, "one reservation is made at a version");
        results.Where(r => r.Outcome != RunAdmissionOutcome.Created).Should().OnlyContain(r => r.Outcome == RunAdmissionOutcome.TreeChanged && r.Run == null);
        foreach (var refused in attempts.Where(a => results.All(r => r.Run?.Id != a.Id)))
        {
            (await stores.Runs.GetAsync(Tenants.First, refused.Id, Ct)).Should().BeNull("a refused child writes nothing");
            (await stores.Sessions.GetAsync(Tenants.First, refused.Session, Ct)).Should().BeNull("nor its session");
        }

        (await stores.Runs.GetAsync(Tenants.First, root.Id, Ct))!.TreeVersion.Should().Be(1);
        var created = results.Single(r => r.Outcome == RunAdmissionOutcome.Created).Run!;
        (await stores.Runs.CreateAsync(Tenants.First, Child("c5") with { Id = created.Id }, Ct)).Outcome.Should().Be(RunAdmissionOutcome.Existing,
            "the same child created again is found, whatever the version");
        (await stores.Runs.CreateAsync(Tenants.First, Child("c6") with { ExpectedTreeVersion = 1 }, Ct)).Outcome.Should().Be(RunAdmissionOutcome.Created);
        (await stores.Runs.GetAsync(Tenants.First, root.Id, Ct))!.TreeVersion.Should().Be(2);
    }

    /// <summary>A tree is listed by its root: the root and every run beneath it, and no run of another tree (design 04, section 10.1; WP-7.1).</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Listing_filters_by_tree()
    {
        var stores = await StoresAsync();
        var root = await CreatedAsync(stores, Tenants.First, NewRun());
        var other = await CreatedAsync(stores, Tenants.First, NewRun());
        var child = await CreatedAsync(stores, Tenants.First, NewRun() with { ParentRun = root.Id, RootRun = root.Id, ParentCallId = "c1", Depth = 1 });
        var grandchild = await CreatedAsync(stores, Tenants.First, NewRun() with { ParentRun = child.Id, RootRun = root.Id, ParentCallId = "c2", Depth = 2 });

        var tree = (await stores.Runs.ListAsync(Tenants.First, new RunQuery { RootRun = root.Id }, Ct)).Items;

        tree.Select(r => r.Id).Should().BeEquivalentTo([root.Id, child.Id, grandchild.Id]);
        tree.Single(r => r.Id == grandchild.Id).Should().Match<RunRecord>(r => r.RootRun == root.Id && r.ParentRun == child.Id && r.ParentCallId == "c2" && r.Depth == 2);
        (await stores.Runs.ListAsync(Tenants.First, new RunQuery { RootRun = other.Id }, Ct)).Items.Should().ContainSingle(r => r.Id == other.Id);
        (await stores.Runs.ListAsync(Tenants.Second, new RunQuery { RootRun = root.Id }, Ct)).Items.Should().BeEmpty("another tenant sees no tree of this one");
    }

    /// <summary>Deleting a run in flight frees its slot, and a limit of zero admits nothing (WP-3.4).</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Deleting_a_run_in_flight_frees_its_slot_and_a_limit_of_zero_admits_nothing()
    {
        var stores = await StoresAsync();
        var first = await CreatedAsync(stores, Tenants.First, NewRun(limit: 1));
        await stores.Runs.DeleteAsync(Tenants.First, first.Id, Ct);

        (await stores.Runs.CreateAsync(Tenants.First, NewRun(limit: 1), Ct)).Outcome.Should().Be(RunAdmissionOutcome.Created);
        (await stores.Runs.CreateAsync(Tenants.Second, NewRun(limit: 0), Ct)).Should().Match<RunAdmission>(a => a.Outcome == RunAdmissionOutcome.QuotaExceeded && a.Run == null);
    }

    /// <summary>A start repeated at the limit returns its run, not a refusal: the run it created holds the slot (WP-3.4).</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_repeated_start_at_the_limit_returns_its_run()
    {
        var stores = await StoresAsync();
        var run = NewRun(key: "once", limit: 1);
        await CreatedAsync(stores, Tenants.First, run);

        var again = await stores.Runs.CreateAsync(Tenants.First, run with { Id = new RunId(Guid.NewGuid().ToString("N")) }, Ct);
        var same = await stores.Runs.CreateAsync(Tenants.First, run, Ct);

        (again.Outcome, again.Run!.Id).Should().Be((RunAdmissionOutcome.Existing, run.Id));
        (same.Outcome, same.Run!.Id).Should().Be((RunAdmissionOutcome.Existing, run.Id));
    }

    /// <summary>Listing is paged newest first, and a page is stable while runs are added.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Listing_is_paged_and_stable()
    {
        var stores = await StoresAsync();
        var created = new List<RunRecord>();
        for (var i = 0; i < 7; i++)
        {
            created.Add(await CreatedAsync(stores, Tenants.First));
        }

        var newestFirst = created.AsEnumerable().Reverse().Select(r => r.Id).ToList();
        var first = await stores.Runs.ListAsync(Tenants.First, new RunQuery { Limit = 3 }, Ct);
        first.Items.Select(r => r.Id).Should().Equal(newestFirst.Take(3));
        first.NextCursor.Should().NotBeNull();
        await CreatedAsync(stores, Tenants.First);
        var second = await stores.Runs.ListAsync(Tenants.First, new RunQuery { Limit = 3, Cursor = first.NextCursor }, Ct);
        second.Items.Select(r => r.Id).Should().Equal(newestFirst.Skip(3).Take(3), "a run added after the first page does not move the pages after it");
        var third = await stores.Runs.ListAsync(Tenants.First, new RunQuery { Limit = 3, Cursor = second.NextCursor }, Ct);
        third.Items.Select(r => r.Id).Should().Equal(newestFirst.Skip(6));
        third.NextCursor.Should().BeNull();
    }

    /// <summary>Listing filters by session, status, agent and time.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Listing_filters_by_session_status_agent_and_time()
    {
        var stores = await StoresAsync();
        var session = new SessionId(Guid.NewGuid().ToString("N"));
        var a = await CreatedAsync(stores, Tenants.First, NewRun(session: session));
        var b = await CreatedAsync(stores, Tenants.First, NewRun(session: session, agent: "billing"));
        var c = await CreatedAsync(stores, Tenants.First, NewRun());
        await stores.Runs.ProjectAsync(Tenants.First, b.Id, new RunProjection { Status = RunStatus.Running, Sequence = 1, At = Next() }, Ct);
        async Task<IEnumerable<RunId>> Ids(RunQuery query) => (await stores.Runs.ListAsync(Tenants.First, query, Ct)).Items.Select(r => r.Id);
        (await Ids(new RunQuery { Session = session })).Should().BeEquivalentTo([a.Id, b.Id]);
        (await Ids(new RunQuery { Status = RunStatus.Running })).Should().Equal(b.Id);
        (await Ids(new RunQuery { Agent = "billing" })).Should().Equal(b.Id);
        (await Ids(new RunQuery { CreatedFrom = b.CreatedAt })).Should().BeEquivalentTo([b.Id, c.Id]);
        (await Ids(new RunQuery { CreatedBefore = b.CreatedAt })).Should().Equal(a.Id);
    }

    /// <summary>A projection only moves forward, and a terminal status is never left.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_projection_only_moves_forward()
    {
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        (await stores.Runs.ProjectAsync(Tenants.First, run.Id, new RunProjection { Status = RunStatus.Running, Sequence = 2, At = Next() }, Ct)).Should().BeTrue();
        (await stores.Runs.ProjectAsync(Tenants.First, run.Id, new RunProjection { Status = RunStatus.Pending, Sequence = 1, At = Next() }, Ct)).Should().BeFalse();
        (await stores.Runs.GetAsync(Tenants.First, run.Id, Ct))!.Status.Should().Be(RunStatus.Running);
        var end = new RunEnd { Reason = RunEndReason.Cancelled, Status = RunStatus.Cancelled, Error = AgentErrorCatalogue.Create(AgentErrorCodes.RunCancelled) };
        (await stores.Runs.ProjectAsync(Tenants.First, run.Id, new RunProjection { Status = RunStatus.Cancelled, Sequence = 3, At = Next(), End = end }, Ct)).Should().BeTrue();
        (await stores.Runs.ProjectAsync(Tenants.First, run.Id, new RunProjection { Status = RunStatus.Running, Sequence = 4, At = Next() }, Ct)).Should().BeFalse();
        var read = await stores.Runs.GetAsync(Tenants.First, run.Id, Ct);
        (read!.Status, read.EndReason, read.ProjectedSequence, read.FinishedAt.HasValue).Should().Be((RunStatus.Cancelled, RunEndReason.Cancelled, 3L, true));
    }

    /// <summary>The run host's reference is kept, and deleting a run removes it with its journal.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Deleting_a_run_removes_it_with_its_journal()
    {
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First, NewRun(key: "k"));
        await stores.Runs.SetHostReferenceAsync(Tenants.First, run.Id, "host-7", Ct);
        (await stores.Runs.GetAsync(Tenants.First, run.Id, Ct))!.HostReference.Should().Be("host-7");
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response(), [], Ct);
        await stores.Runs.DeleteAsync(Tenants.Second, run.Id, Ct);
        (await stores.Runs.GetAsync(Tenants.First, run.Id, Ct)).Should().NotBeNull("a delete with another tenant's identifier removes nothing");
        await stores.Runs.DeleteAsync(Tenants.First, run.Id, Ct);
        (await stores.Runs.GetAsync(Tenants.First, run.Id, Ct)).Should().BeNull();
        (await stores.Runs.FindByIdempotencyKeyAsync(Tenants.First, "k", Ct)).Should().BeNull();
        (await stores.Journal.ReadAsync(Tenants.First, run.Id, 0, Ct)).Should().Be(new StepJournalView(null, null));
    }
}
