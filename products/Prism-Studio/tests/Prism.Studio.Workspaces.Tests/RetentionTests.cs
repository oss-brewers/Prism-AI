using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Prism.Studio.Infrastructure.Operations;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces.Lifecycle;
using Prism.Studio.Workspaces.Retention;

namespace Prism.Studio.Workspaces.Tests;

/// <summary>T11.6: the workspace's retention settings, within the deployment's bounds, and their projection to Prism-Agents.</summary>
public sealed class RetentionSettingsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Principal Member(WorkspaceRole role) =>
        new Principal(new WorkspaceId("acme"), "user:ana", PrincipalKind.User).WithPermissions(PermissionMap.For(role));

    private static RetentionService Service() =>
        new(null!, new WorkspaceContext(), Options.Create(new RetentionBounds { MaxDays = 365 }), TimeProvider.System, null!, []);

    [Fact]
    public async Task A_setting_outside_the_deployments_bounds_is_refused_and_only_an_administrator_reads_or_changes_them()
    {
        using (WorkspaceContext.Begin(Member(WorkspaceRole.Admin), WorkspaceRole.Admin))
        {
            (await Service().SetAsync(new RetentionView { RunsDays = 366 }, Ct)).Error!.Fields.Single().Field.Should().Be("runsDays");
            (await Service().SetAsync(new RetentionView { UploadsDays = 0 }, Ct)).Error!.Fields.Single().Field.Should().Be("uploadsDays");
            (await Service().SetAsync(null, Ct)).Error!.Fields.Single().Field.Should().Be("body");
        }

        using (WorkspaceContext.Begin(Member(WorkspaceRole.Builder), WorkspaceRole.Builder))
        {
            (await Service().GetAsync(Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
            (await Service().SetAsync(new RetentionView { RunsDays = 30 }, Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
        }
    }

    [Fact]
    public void The_workspaces_runs_and_sessions_are_projected_to_prism_agents_and_its_other_fields_are_left_as_they_are()
    {
        Desired.Retention(new RetentionSettings()).Should().BeNull("a workspace that keeps everything leaves the component's own");
        var retention = Desired.Retention(new RetentionSettings { RunsDays = 30, TranscriptsDays = 7 });
        retention.Should().Be(new AgentRetention(TimeSpan.FromDays(30), null));

        var current = new AgentTenantSettings { Retention = new AgentRetention(TimeSpan.FromDays(400), TimeSpan.FromDays(400)), CaptureContent = true };
        Desired.Merge(current, new AgentsProjection { Retention = retention }).Retention.Should().Be(retention);
        Desired.Merge(current, new AgentsProjection()).Retention.Should().Be(current.Retention);
        RetentionService.Fields(new RetentionSettings()).Should().HaveCount(7);
        RetentionView.Of(new RetentionView { VersionsDays = 90, WebhookCallsDays = 14 }.ToSettings()).Should().Be(new RetentionView { VersionsDays = 90, WebhookCallsDays = 14 });
    }

    [Fact]
    public void A_subject_names_a_person_by_their_identifier_or_names_a_visitor()
    {
        var id = Guid.NewGuid();
        MembershipPrivacy.PersonOf($"user:{id}").Should().Be(id);
        MembershipPrivacy.PersonOf(id.ToString()).Should().Be(id);
        MembershipPrivacy.PersonOf("visitor-7").Should().BeNull();
    }
}

/// <summary>T11.6: the retention work and its partitions, against PostgreSQL.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RetentionWorkTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_kind_is_removed_at_its_age_and_not_before_and_two_months_of_partitions_ahead_always_exist()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        await rig.CreateAsync(SagaRig.Acme);
        var store = new RetentionStore(rig.Source, rig.System);
        await store.SetAsync(SagaRig.Acme, new RetentionSettings { RunsDays = 30 }, rig.Time.GetUtcNow(), Ct);
        (await store.GetAsync(SagaRig.Acme, Ct)).Should().Be(new RetentionSettings { RunsDays = 30 });
        (await store.ListAsync(Ct)).Should().ContainSingle(w => w.Workspace == SagaRig.Acme);

        // A delivered audit record and a closed rate counter past their bounds go; younger ones stay.
        var now = rig.Time.GetUtcNow();
        await rig.ExecuteAsync($"""
            INSERT INTO prism_studio.audit_outbox (workspace_id, entry, created_at, delivered_at) VALUES
              ('acme', '{"{}"}', '{now.AddDays(-30):O}', '{now.AddDays(-8):O}'), ('acme', '{"{}"}', '{now.AddDays(-2):O}', '{now.AddDays(-1):O}'), ('acme', '{"{}"}', '{now.AddDays(-30):O}', NULL);
            INSERT INTO prism_studio.rate_counters (key, window_start, count) VALUES ('old', '{now.AddDays(-3):O}', 1), ('new', '{now.AddMinutes(-1):O}', 1);
            SELECT prism_studio.create_month_partitions('messages', '2010-01-01', 1);
            """);
        var participant = new Recorder();
        var work = new RetentionWork(null!, store, [participant], rig.Source, rig.System, Options.Create(new RetentionBounds { MaxDays = 3650 }), rig.Time,
            NullLogger<RetentionWork>.Instance);
        var removed = await work.RunOnceAsync(Ct);

        removed["audit"].Should().Be(1);
        removed["rate-counters"].Should().Be(1);
        removed["partitions"].Should().Be(1, "January 2010 is older than any workspace may keep a transcript");
        participant.Seen.Should().ContainSingle().Which.Should().Be((SagaRig.Acme, new RetentionSettings { RunsDays = 30 }));
        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.audit_outbox")).Should().Be(2);
        (await rig.ScalarAsync<long>("SELECT count(*) FROM pg_class WHERE relname = 'messages_201001'")).Should().Be(0);
        var thisMonth = $"messages_{now:yyyyMM}";
        (await rig.ScalarAsync<long>($"SELECT count(*) FROM pg_class WHERE relname = '{thisMonth}'")).Should().Be(1, "the current month is never dropped");
    }

    private sealed class Recorder : IRetentionParticipant
    {
        public List<(WorkspaceId, RetentionSettings)> Seen { get; } = [];

        public string Name => "recorder";

        public ValueTask<int> ApplyAsync(WorkspaceId workspace, RetentionSettings settings, DateTimeOffset now, CancellationToken ct)
        {
            Seen.Add((workspace, settings));
            return ValueTask.FromResult(0);
        }
    }
}

/// <summary>T11.6: a person's request as an operation that resumes, against PostgreSQL.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class PrivacyRequestTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_delete_runs_every_part_reports_what_each_did_and_an_interrupted_request_resumes()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        await rig.CreateAsync(SagaRig.Acme);
        var store = new PrivacyStore(rig.Source);
        var flaky = new Part("flaky") { FailuresLeft = 1 };
        var worker = new PrivacyWorker(rig.Jobs, store, [new Part("apps"), flaky, new MembershipPrivacy(rig.Source)], rig.Time, NullLogger<PrivacyWorker>.Instance);
        var admin = new Principal(SagaRig.Acme, "user:ana", PrincipalKind.User).WithPermissions(PermissionMap.For(WorkspaceRole.Admin));
        PrivacyRequestView request;
        using (WorkspaceContext.Begin(admin, WorkspaceRole.Admin))
        {
            var service = new PrivacyService(store, rig.Jobs, new WorkspaceContext(), rig.Time, rig.Audit);
            (await service.RequestAsync(new PrivacyRequestBody { Subject = "user:x", Kind = "forget" }, Ct)).Error!.Fields.Single().Field.Should().Be("kind");
            (await service.RequestAsync(new PrivacyRequestBody { Subject = "a b", Kind = "delete" }, Ct)).Error!.Fields.Single().Field.Should().Be("subject");
            request = (await service.RequestAsync(new PrivacyRequestBody { Subject = $"user:{SagaRig.AnaId}", Kind = "delete" }, Ct)).Value;
        }

        rig.Audit.Records.Should().Contain(r => r.Entry.Action == "studio.privacy.requested" && r.Entry.TargetId == $"user:{SagaRig.AnaId}");
        (await worker.RunOnceAsync(Ct)).Should().Be(1);
        var failed = (await store.FindAsync(SagaRig.Acme, request.Id, Ct))!;
        failed.State.Should().Be(OperationStates.Failed);
        failed.Error.Should().Contain("flaky");

        rig.Time.Advance(TimeSpan.FromMinutes(2));
        (await worker.RunOnceAsync(Ct)).Should().Be(1, "the failed request is taken up again");
        var done = (await store.FindAsync(SagaRig.Acme, request.Id, Ct))!;
        done.State.Should().Be(OperationStates.Succeeded);
        done.Report.Select(p => p.Part).Should().Equal("apps", "flaky", "workspaces");
        (await rig.ScalarAsync<long>($"SELECT count(*) FROM prism_studio.workspace_members WHERE user_id = '{SagaRig.AnaId}' AND role <> 'owner'")).Should().Be(0);
    }

    [Fact]
    public async Task A_deleted_account_is_erased_in_each_of_its_workspaces_as_an_administrators_delete_would_be_once_for_an_event_delivered_twice()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        await rig.CreateAsync(SagaRig.Acme);
        await rig.CreateAsync(SagaRig.Globex);
        var store = new PrivacyStore(rig.Source);
        var service = new PrivacyService(store, rig.Jobs, new WorkspaceContext(), rig.Time, rig.Audit);
        var handler = new UserDeletedPrivacyHandler(rig.Source, service);
        handler.Types.Should().Equal(Identity.Contracts.UserDeleted.EventType);
        var message = new Infrastructure.Messaging.OutboxMessage(Guid.NewGuid(), Identity.Contracts.UserDeleted.EventType,
            JsonSerializer.SerializeToElement(new { userId = SagaRig.AnaId.ToString("D") }), Workspace: null, rig.Time.GetUtcNow());

        // As the outbox delivers it: with no scope open, and at least once.
        await handler.HandleAsync(message, Ct);
        await handler.HandleAsync(message, Ct);
        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.jobs WHERE queue = 'privacy'")).Should().Be(2, "a request delivered again whose job waits is not queued again");

        var subject = $"user:{SagaRig.AnaId:D}";
        foreach (var workspace in new[] { SagaRig.Acme, SagaRig.Globex })
        {
            var request = (await store.FindAsync(workspace, UserDeletedPrivacyHandler.RequestId(message.Id, workspace), Ct))!;
            (request.Subject, request.Kind, request.State).Should().Be((subject, "delete", OperationStates.Queued));
            rig.Audit.Records.Should().ContainSingle(r => r.Workspace == workspace && r.Entry.Action == "studio.privacy.requested")
                .Which.Entry.Should().Match<AuditEntry>(e => e.ActorKind == "system" && e.ActorId == PrivacyService.SystemActor && e.TargetId == subject
                                                            && e.Details["reason"] == Identity.Contracts.UserDeleted.EventType && e.Details["kind"] == "delete");
        }

        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.privacy_requests")).Should().Be(2, "one request in each workspace, whatever the deliveries");
        (await rig.ScalarAsync<string>("SELECT string_agg(DISTINCT requested_by, ',') FROM prism_studio.privacy_requests")).Should().Be(PrivacyService.SystemActor);

        // The worker runs them as it runs an administrator's: every part, for the person.
        var part = new Part("apps");
        var worker = new PrivacyWorker(rig.Jobs, store, [part, new MembershipPrivacy(rig.Source)], rig.Time, NullLogger<PrivacyWorker>.Instance);
        while (await worker.RunOnceAsync(Ct) > 0)
        {
        }

        foreach (var workspace in new[] { SagaRig.Acme, SagaRig.Globex })
        {
            var done = (await store.FindAsync(workspace, UserDeletedPrivacyHandler.RequestId(message.Id, workspace), Ct))!;
            done.State.Should().Be(OperationStates.Succeeded);
            done.Report.Select(p => p.Part).Should().Equal("apps", "workspaces");
        }

        part.Deleted.Should().BeEquivalentTo([(SagaRig.Acme, subject), (SagaRig.Globex, subject)], "each part erases the person in each workspace");

        // An event without a person, or of someone in no workspace, asks nothing.
        await handler.HandleAsync(message with { Id = Guid.NewGuid(), Payload = JsonSerializer.SerializeToElement(new { }) }, Ct);
        await handler.HandleAsync(message with { Id = Guid.NewGuid(), Payload = JsonSerializer.SerializeToElement(new { userId = 7 }) }, Ct);
        await handler.HandleAsync(message with { Id = Guid.NewGuid(), Payload = JsonSerializer.SerializeToElement(new { userId = Guid.NewGuid() }) }, Ct);
        (await rig.ScalarAsync<long>("SELECT count(*) FROM prism_studio.privacy_requests")).Should().Be(2);
    }

    [Fact]
    public async Task An_export_holds_what_each_part_exported()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        await rig.CreateAsync(SagaRig.Acme);
        var store = new PrivacyStore(rig.Source);
        var request = new PrivacyRequestView(Guid.NewGuid(), "user:ana", "export", OperationStates.Queued, rig.Time.GetUtcNow());
        await store.AddAsync(SagaRig.Acme, request, "user:admin", Ct);
        var worker = new PrivacyWorker(rig.Jobs, store, [new Part("apps")], rig.Time, NullLogger<PrivacyWorker>.Instance);
        (await worker.RunAsync(SagaRig.Acme, request, Ct)).Should().BeTrue();
        var done = (await store.FindAsync(SagaRig.Acme, request.Id, Ct))!;
        done.Export!.Value.GetProperty("apps").GetProperty("what").GetString().Should().Be("exported");
    }

    [Fact]
    public async Task The_requests_are_listed_newest_first_a_page_at_a_time_for_whoever_may_ask_one()
    {
        await using var rig = await SagaRig.CreateAsync(postgres);
        await rig.CreateAsync(SagaRig.Acme);
        var store = new PrivacyStore(rig.Source);
        var service = new PrivacyService(store, rig.Jobs, new WorkspaceContext(), rig.Time, rig.Audit);
        var admin = new Principal(SagaRig.Acme, "user:ana", PrincipalKind.User).WithPermissions(PermissionMap.For(WorkspaceRole.Admin));
        var asked = new List<Guid>();
        using (WorkspaceContext.Begin(admin, WorkspaceRole.Admin))
        {
            foreach (var (subject, kind) in new[] { ("user:one", "export"), ("visitor-2", "delete"), ("user:one", "delete") })
            {
                asked.Add((await service.RequestAsync(new PrivacyRequestBody { Subject = subject, Kind = kind }, Ct)).Value.Id);
                rig.Time.Advance(TimeSpan.FromSeconds(1));
            }
        }

        // The erasure a deleted account starts is listed with the administrators', asked by the system.
        var system = (await service.DeleteForAsync(SagaRig.Acme, Guid.NewGuid(), "user:gone", "identity.user_deleted", Ct))!;

        using (WorkspaceContext.Begin(admin, WorkspaceRole.Admin))
        {
            var first = (await service.ListAsync(null, null, 3, Ct)).Value;
            first.Items.Select(r => r.Id).Should().Equal(system.Id, asked[2], asked[1]);
            first.Items[0].Should().Match<PrivacyRequestView>(r => r.RequestedBy == PrivacyService.SystemActor && r.Kind == "delete" && r.Subject == "user:gone" && r.State == OperationStates.Queued);
            first.Items[1].Should().Match<PrivacyRequestView>(r => r.RequestedBy == "user:ana" && r.Subject == "user:one" && r.Export == null);
            first.NextCursor.Should().NotBeNull();
            var second = (await service.ListAsync(null, first.NextCursor, 3, Ct)).Value;
            second.Items.Select(r => r.Id).Should().Equal(asked[0]);
            second.NextCursor.Should().BeNull();

            (await service.ListAsync("user:one", null, 50, Ct)).Value.Items.Select(r => r.Kind).Should().Equal("delete", "export");
            (await service.ListAsync(null, "not-a-cursor", 50, Ct)).Error!.Fields.Single().Field.Should().Be("cursor");
            (await service.GetAsync(asked[0], Ct)).Value.RequestedBy.Should().Be("user:ana");
        }

        foreach (var role in new[] { WorkspaceRole.Viewer, WorkspaceRole.Builder })
        {
            using (WorkspaceContext.Begin(new Principal(SagaRig.Acme, "user:bo", PrincipalKind.User), role))
            {
                (await service.ListAsync(null, null, 50, Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden);
            }
        }

        // Another workspace's administrator reads none of them.
        await rig.CreateAsync(SagaRig.Globex);
        using (WorkspaceContext.Begin(new Principal(SagaRig.Globex, "user:ana", PrincipalKind.User), WorkspaceRole.Admin))
        {
            (await service.ListAsync(null, null, 50, Ct)).Value.Items.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task An_export_holds_prism_agents_records_of_the_runs_the_person_started_and_says_what_it_does_not_hold()
    {
        var by = new Principal(SagaRig.Acme, PrivacyService.SystemActor, PrincipalKind.System).WithPermissions(["runs.read", "runs.read_content"]);
        var agents = new FakeAgentPlane { EnforcePermissions = true };
        var run = new RunId("run_1");
        agents.Recorded(SagaRig.Acme, new AgentRunRecord(run, "helper", "Completed")
        {
            AgentVersion = "3",
            InputTokens = 12,
            ToolCalls = [new AgentToolCallRecord(1, "c1", "orders-lookup") { Arguments = JsonSerializer.SerializeToElement(new { order = "A-17" }), State = "Completed" }],
            Sources = [new AgentSourceRecord(1, "doc-1") { DocumentName = "Returns.pdf" }],
        }, []);
        var runs = new Runs(new SubjectRun("run_1", "agents", DateTimeOffset.UnixEpoch), new SubjectRun("run_gone", "agents", DateTimeOffset.UnixEpoch),
            new SubjectRun("flow_1", "workflow", DateTimeOffset.UnixEpoch));

        var part = await new AgentsPrivacy(agents, runs).ExportAsync(by, "user:ana", Ct);

        part.Count.Should().Be(1, "a run Prism-Agents keeps no longer and a flow's instance have no record there");
        runs.Asked.Should().Equal("user:ana");
        var exported = part.Exported!.Value;
        var only = exported.GetProperty("runs").EnumerateArray().Single();
        only.GetProperty("run").GetString().Should().Be("run_1");
        only.GetProperty("agent").GetString().Should().Be("helper");
        only.GetProperty("toolCalls")[0].GetProperty("arguments").GetProperty("order").GetString().Should().Be("A-17");
        only.GetProperty("sources")[0].GetProperty("name").GetString().Should().Be("Returns.pdf");
        exported.GetProperty("notIncluded").EnumerateArray().Select(n => n.GetString()).Should().ContainSingle().Which.Should().Contain("sessions and memory");

        // Without the module that links runs to people, the export says that the runs are not in it.
        var bare = await new AgentsPrivacy(agents).ExportAsync(by, "user:ana", Ct);
        bare.Count.Should().Be(0);
        bare.Exported!.Value.GetProperty("notIncluded").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task An_export_holds_what_prism_rag_remembers_of_the_person_in_each_binding_and_reports_a_binding_it_could_not_read()
    {
        var by = new Principal(SagaRig.Acme, PrivacyService.SystemActor, PrincipalKind.System).WithPermissions(["rag.knowledge.read", "rag.admin.manage"]);
        var context = new FakeContextPlane().Bind(SagaRig.Acme, "docs").Bind(SagaRig.Acme, "down").Bind(SagaRig.Acme, "bare");
        var asked = new List<string>();
        context.Forwarded = (binding, request) =>
        {
            asked.Add($"{binding} {request.Method} {request.Path}?{request.Query}");
            if (binding == "down")
            {
                return new ForwardedResponse(503);
            }

            // The binding 'bare' has no tenant for the workspace in its Prism-RAG: it answers that there is nothing there.
            object? answer = binding == "bare" ? null : request.Path switch
            {
                "rag/v1/memories" => new[] { new { id = "m1", name = "Customers" }, new { id = "m2", name = "Empty" } },

                // Two pages of items: the person's are kept, another's are not.
                "rag/v1/memories/m1/items" when request.Query == "limit=200" => new
                {
                    items = new[] { new { id = "i1", endUser = "user:ana", content = "Prefers email." }, new { id = "i2", endUser = "user:bo", content = "Calls on Fridays." } },
                    nextCursor = "p2",
                },
                "rag/v1/memories/m1/items" when request.Query == "limit=200&cursor=p2" => new { items = new[] { new { id = "i3", endUser = "user:ana", content = "Lives in Leeds." } } },
                "rag/v1/memories/m1/messages" => new { items = new[] { new { id = "s1", endUser = "user:ana", content = "Write to me by email." } } },
                "rag/v1/memories/m2/items" or "rag/v1/memories/m2/messages" => new { items = Array.Empty<object>() },
                _ => null,
            };
            return answer is null ? null : new ForwardedResponse(200) { Body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(answer)) };
        };

        var part = await new ContextPrivacy(context, new Bindings("docs", "down", "bare")).ExportAsync(by, "user:ana", Ct);

        part.Count.Should().Be(3, "two items and a message name the person");
        part.Error.Should().Contain("down").And.NotContain("bare", "a binding without memories for the workspace has nothing to export");
        var exported = part.Exported!.Value;
        var binding = exported.GetProperty("bindings").EnumerateArray().Single();
        binding.GetProperty("binding").GetString().Should().Be("docs");
        var memory = binding.GetProperty("memories").EnumerateArray().Single();
        memory.GetProperty("name").GetString().Should().Be("Customers");
        memory.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()).Should().Equal("i1", "i3");
        memory.GetProperty("messages")[0].GetProperty("content").GetString().Should().Be("Write to me by email.");
        exported.GetProperty("notIncluded").EnumerateArray().Select(n => n.GetString()).Should().ContainSingle().Which.Should().Contain("documents");
        asked.Should().OnlyContain(a => a.Contains(" GET ", StringComparison.Ordinal), "an export only reads");
    }

    private sealed class Runs(params SubjectRun[] runs) : ISubjectRuns
    {
        public List<string> Asked { get; } = [];

        public ValueTask<IReadOnlyList<SubjectRun>> ListAsync(WorkspaceId workspace, string subject, int limit, CancellationToken ct)
        {
            Asked.Add(subject);
            return ValueTask.FromResult<IReadOnlyList<SubjectRun>>([.. runs.Take(limit)]);
        }
    }

    private sealed class Bindings(params string[] slugs) : IContextBindingSource
    {
        public ValueTask<IReadOnlyList<ContextBinding>> ListAsync(WorkspaceId workspace, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<ContextBinding>>([.. slugs.Select(slug => new ContextBinding(slug, slug, ContextBindingMode.InProcess))]);

        public ValueTask<ContextBinding?> FindAsync(WorkspaceId workspace, string slug, CancellationToken ct) =>
            ValueTask.FromResult(slugs.Contains(slug) ? new ContextBinding(slug, slug, ContextBindingMode.InProcess) : null);
    }

    private sealed class Part(string name) : IPrivacyParticipant
    {
        public int FailuresLeft { get; set; }

        public List<(WorkspaceId Workspace, string Subject)> Deleted { get; } = [];

        public string Name => name;

        public ValueTask<PrivacyPart> ExportAsync(Principal by, string subject, CancellationToken ct) =>
            ValueTask.FromResult(new PrivacyPart(name, 1) { Exported = JsonSerializer.SerializeToElement(new { what = "exported" }) });

        public ValueTask<PrivacyPart> DeleteAsync(Principal by, string subject, CancellationToken ct)
        {
            if (FailuresLeft-- > 0)
            {
                throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnavailable, "down"));
            }

            Deleted.Add((by.Workspace, subject));
            return ValueTask.FromResult(new PrivacyPart(name, 1));
        }
    }
}
