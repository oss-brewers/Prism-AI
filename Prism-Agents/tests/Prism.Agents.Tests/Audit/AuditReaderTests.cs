using System.Diagnostics;
using System.Text;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Prism.Agents.Audit;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Management;

namespace Prism.Agents.Tests.Audit;

/// <summary>WP-3.8: the audit reader a caller reaches (design 09, section 8.3; SEC-15) and the writer port (design 09, sections 8.1 and 8.2).
/// Each member of the reader needs its permission, a refusal is audited, an export and a verification are audited; the writer names the trace,
/// retries, and fails the action with <c>store.unavailable</c> when the record cannot be written.</summary>
[Trait("Category", "Component")]
public sealed class AuditReaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(Permissions.AuditRead)]
    [InlineData(Permissions.AuditExport)]
    [InlineData(Permissions.AuditVerify)]
    public async Task Each_member_needs_its_permission_and_a_refusal_is_audited(string permission)
    {
        await using var host = await AgentTestHost.Create().Authorizing().BuildAsync(Ct);
        var reader = host.Services.GetRequiredService<IAuditReader>();
        var others = Callers.With([.. new[] { Permissions.AuditRead, Permissions.AuditExport, Permissions.AuditVerify }.Where(p => p != permission)]);

        var act = Act(reader, others, permission);

        (await act.Should().ThrowAsync<PermissionDeniedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.AuthForbidden);
        var refusal = (await host.AuditAsync()).Should().ContainSingle().Which;
        (refusal.Action, refusal.Details["permission"], refusal.TargetKind).Should().Be((AuditActions.AuthorizationRefused, permission, "tenant"));
        await Act(reader, Callers.With(permission), permission).Should().NotThrowAsync();
    }

    [Fact]
    public async Task A_read_returns_the_range_with_its_filters_and_is_not_audited()
    {
        await using var host = await AgentTestHost.Create().Authorizing().BuildAsync(Ct);
        var writer = host.Services.GetRequiredService<IAuditWriter>();
        var run = RunId.New(host.Time);
        await writer.WriteAsync(TenantId.Default, Draft(host, "a") with { Run = run }, Ct);
        await writer.WriteAsync(TenantId.Default, Draft(host, "b") with { Action = AuditActions.RunCancel }, Ct);
        var reader = host.Services.GetRequiredService<IAuditReader>();

        (await reader.ReadAsync(Callers.With(Permissions.AuditRead), TenantId.Default, AuditRange.All, Ct).ToListAsync(Ct)).Should().HaveCount(2);
        (await reader.ReadAsync(Callers.With(Permissions.AuditRead), TenantId.Default, new AuditRange { Run = run }, Ct).ToListAsync(Ct)).Should().ContainSingle()
            .Which.TargetId.Should().Be("a");
        (await host.AuditAsync()).Should().HaveCount(2, "a read is not audited; an export and a verification are");
    }

    [Fact]
    public async Task An_export_verifies_by_itself_and_is_audited_after_it()
    {
        await using var host = await AgentTestHost.Create().Authorizing().BuildAsync(Ct);
        var writer = host.Services.GetRequiredService<IAuditWriter>();
        for (var i = 0; i < 4; i++)
        {
            await writer.WriteAsync(TenantId.Default, Draft(host, $"call-{i}"), Ct);
        }

        using var export = new MemoryStream();
        await host.Services.GetRequiredService<IAuditReader>().ExportAsync(Callers.With(Permissions.AuditExport), TenantId.Default, new AuditRange { FromSequence = 2, ToSequence = 3 },
            export, Ct);

        export.Position = 0;
        (await AuditExport.VerifyAsync(export, Ct)).Should().Be(new AuditVerification(true, 2));
        var audited = (await host.AuditAsync())[^1];
        (audited.Action, audited.TargetKind, audited.TargetId, audited.Outcome, audited.ActorId).Should()
            .Be((AuditActions.AuditExport, AuditReader.RangeTarget, "2..3", AuditOutcomes.Succeeded, "user:ana"));
        (audited.Details["records"], audited.Details["anchor_sequence"], audited.Details["last_sequence"]).Should().Be(("2", "1", "3"));
        Encoding.UTF8.GetString(export.ToArray()).Should().Contain(audited.Details["digest"]);
    }

    [Fact]
    public async Task A_filtered_range_is_not_exported()
    {
        await using var host = await AgentTestHost.Create().Authorizing().BuildAsync(Ct);
        using var export = new MemoryStream();
        var act = async () => await host.Services.GetRequiredService<IAuditReader>().ExportAsync(Callers.With(Permissions.AuditExport), TenantId.Default,
            new AuditRange { Action = AuditActions.ToolCall }, export, Ct);
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task A_verification_is_audited_with_what_it_found()
    {
        await using var host = await AgentTestHost.Create().Authorizing().BuildAsync(Ct);
        var writer = host.Services.GetRequiredService<IAuditWriter>();
        await writer.WriteAsync(TenantId.Default, Draft(host, "a"), Ct);
        await writer.WriteAsync(TenantId.Default, Draft(host, "b"), Ct);
        var store = (Prism.Agents.Storage.InMemory.InMemoryAuditStore)host.Services.GetRequiredService<IAuditStore>();
        store.Tamper(TenantId.Default, chain => chain[1] = chain[1] with { TargetId = "changed" });

        var result = await host.Services.GetRequiredService<IAuditReader>().VerifyAsync(Callers.With(Permissions.AuditVerify), TenantId.Default, AuditRange.All, Ct);

        (result.Intact, result.FirstBrokenSequence).Should().Be((false, 2L));
        var audited = (await host.AuditAsync())[^1];
        (audited.Action, audited.Outcome, audited.Details["first_broken_sequence"], audited.Details["checked"]).Should()
            .Be((AuditActions.AuditVerify, AuditOutcomes.Failed, "2", "2"));
    }

    [Fact]
    public async Task An_export_whose_record_cannot_be_written_fails()
    {
        var store = Substitute.For<IAuditStore>();
        store.ReadAsync(default, default!, default).ReturnsForAnyArgs(AsyncEnumerable.Empty<AuditRecord>());
        store.AppendAsync(default, default!, default).ReturnsForAnyArgs<ValueTask<AuditRecord>>(_ => throw new TimeoutException("no database"));
        await using var host = await AgentTestHost.Create().Authorizing().WithServices(s => s.AddSingleton(store)).BuildAsync(Ct);
        using var export = new MemoryStream();

        var act = async () => await host.Services.GetRequiredService<IAuditReader>().ExportAsync(Callers.With(Permissions.AuditExport), TenantId.Default, AuditRange.All, export, Ct);

        (await act.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.StoreUnavailable);
        await store.ReceivedWithAnyArgs(AuditWriter.Attempts).AppendAsync(default, default!, default);
    }

    [Fact]
    public async Task The_writer_names_the_current_trace_and_keeps_a_trace_given()
    {
        await using var host = await AgentTestHost.Create().BuildAsync(Ct);
        var writer = host.Services.GetRequiredService<IAuditWriter>();
        using var activity = new Activity("audit-test").SetIdFormat(ActivityIdFormat.W3C).Start();

        var traced = await writer.WriteAsync(TenantId.Default, Draft(host, "a"), Ct);
        var given = await writer.WriteAsync(TenantId.Default, Draft(host, "b") with { TraceId = "given" }, Ct);

        traced.TraceId.Should().Be(activity.TraceId.ToHexString());
        given.TraceId.Should().Be("given");
    }

    [Fact]
    public async Task The_writer_retries_a_failed_write_and_a_write_that_succeeds_on_a_retry_is_stored()
    {
        var inner = new Prism.Agents.Storage.InMemory.InMemoryStores(TimeProvider.System).Audit;
        var store = Substitute.For<IAuditStore>();
        var failures = 2;
        store.AppendAsync(default, default!, default).ReturnsForAnyArgs(call => failures-- > 0
            ? throw new TimeoutException("a blip")
            : inner.AppendAsync(call.Arg<TenantId>(), call.Arg<AuditRecordDraft>(), call.Arg<CancellationToken>()));
        var writer = new AuditWriter(store);

        var record = await writer.WriteAsync(TenantId.Default, new AuditRecordDraft
        {
            ActorKind = AuditActorKinds.System,
            ActorId = "test",
            Action = AuditActions.ToolDenied,
            TargetKind = "tool",
            TargetId = "x",
            Outcome = AuditOutcomes.Denied,
            At = DateTimeOffset.UnixEpoch,
        }, Ct);

        record.Sequence.Should().Be(1);
        await store.ReceivedWithAnyArgs(3).AppendAsync(default, default!, default);
    }

    [Fact]
    public async Task A_cancelled_write_is_not_retried()
    {
        var store = Substitute.For<IAuditStore>();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        store.AppendAsync(default, default!, default).ReturnsForAnyArgs<ValueTask<AuditRecord>>(_ => throw new OperationCanceledException(cancelled.Token));
        var act = async () => await new AuditWriter(store).WriteAsync(TenantId.Default, new AuditRecordDraft
        {
            ActorKind = AuditActorKinds.System,
            ActorId = "test",
            Action = AuditActions.ToolDenied,
            TargetKind = "tool",
            TargetId = "x",
            Outcome = AuditOutcomes.Denied,
            At = DateTimeOffset.UnixEpoch,
        }, cancelled.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
        await store.ReceivedWithAnyArgs(1).AppendAsync(default, default!, default);
    }

    private static Func<Task> Act(IAuditReader reader, System.Security.Claims.ClaimsPrincipal caller, string permission) => permission switch
    {
        Permissions.AuditRead => async () => await reader.ReadAsync(caller, TenantId.Default, AuditRange.All, Ct).ToListAsync(Ct),
        Permissions.AuditExport => async () => await reader.ExportAsync(caller, TenantId.Default, AuditRange.All, Stream.Null, Ct),
        _ => async () => await reader.VerifyAsync(caller, TenantId.Default, AuditRange.All, Ct),
    };

    private static AuditRecordDraft Draft(AgentTestHost host, string target) => new()
    {
        ActorKind = AuditActorKinds.Agent,
        ActorId = "support",
        Action = AuditActions.ToolCall,
        TargetKind = "tool",
        TargetId = target,
        Outcome = AuditOutcomes.Succeeded,
        At = host.Time.GetUtcNow(),
    };
}
