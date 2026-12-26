using PrismRag.Abstractions.Operations;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismRag.Identity.Contracts;
using PrismRag.Platform.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Platform.Tests;

/// <summary>
/// The scripted compliance scenario of the evidence pack (WP-10.7; NFR-SEC-016, NFR-PRIV-003, product E5-3): through the
/// whole API host and its ingestion workers, an administrator, an owner and a member go through a workspace's life —
/// a failed and a successful sign-in, a team with an invited member whose role changes, an API key made and revoked, a
/// provider, a dataset with an indexed document, an answered question, a retention setting, an export, the document's
/// deletion, the member's removal and the workspace's deletion. The administrator then exports the whole audit log, which
/// must hold each of the scenario's actions with its actor, workspace and outcome, no secret, and a hash chain that an
/// auditor can verify from the export alone (and that breaks where a copy is changed); and the deletion check of the
/// administration (<c>DeletionCompletenessChecker</c>) must find nothing left of the document and the workspace. In the
/// pack's run (<c>PRISM_RAG_EVIDENCE_DIR</c>) the export, the verification and the deletion reports are written to the pack.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class ComplianceScenarioTests(PostgresFixture server) : IAsyncLifetime
{
    /// <summary>The actions the scenario must leave in the audit log, in the order it takes them.</summary>
    public static readonly IReadOnlyList<string> ScenarioActions =
    [
        "auth.sign_in", "workspace.create", "workspace.member_invite", "workspace.invitation_accept", "workspace.member_role_change",
        "api_key.create", "api_key.revoke", "provider_instance.create", "retention.change", "workspace.export", "workspace.export_download",
        "document.delete", "workspace.member_remove", "workspace.delete",
    ];

    private static readonly JsonSerializerOptions _indented = new(JsonSerializerOptions.Web) { WriteIndented = true };
    private readonly ScriptedCompletions _script = new();
    private DataLifecycleApi _api = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _api = await DataLifecycleApi.StartAsync(server, workers: true, script: _script);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task The_scenario__leaves_a_verifiable_audit_trail__and_no_data_of_what_was_deleted()
    {
        var administrator = await _api.AdministratorAsync();
        var owner = await _api.SignUpAsync("Compliance owner");
        var member = await _api.SignUpAsync("Compliance member");
        var started = await LastSequenceAsync();

        // Sign-in: one refused, one accepted.
        var stranger = _api.NewBrowser();
        await stranger.RefreshAntiforgeryAsync();
        (await stranger.PostAsync("/api/v1/auth/sign-in", new SignInRequest(owner.Email, "not the passphrase at all"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await owner.Browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest(owner.Email, ApiTestHost.Password))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await owner.Browser.RefreshAntiforgeryAsync();

        // A team with a member whose role changes, and an API key made and revoked.
        var team = await DataLifecycleApi.TeamAsync(owner, "Compliance team", (member, "viewer"));
        owner.Browser.Workspace = null;
        (await owner.Browser.SendAsync(HttpMethod.Patch, $"/api/v1/workspaces/{team}/members/{member.Id}", new ChangeMemberRoleRequest("editor"))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        owner.Browser.Workspace = team;
        var key = await DataLifecycleApi.ReadAsync<CreatedApiKeyResponse>(await owner.Browser.PostAsync("/api/v1/api-keys", new CreateApiKeyRequest("compliance key", ["datasets:read"])));
        (await owner.Browser.SendAsync(HttpMethod.Delete, $"/api/v1/api-keys/{key.Key.Id}", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Content: a provider, a dataset with an indexed document, an answered question.
        await DataLifecycleApi.ModelsAsync(owner, team);
        var (dataset, _) = await DataLifecycleApi.DatasetAsync(owner, team, "Personnel files");
        var document = await DataLifecycleApi.DocumentAsync(owner, team, dataset, "personnel.txt", "The personnel file records the employee's start date and the training plan.", parse: true);
        await DataLifecycleApi.IndexedAsync(owner, team, dataset, document);
        var assistant = await DataLifecycleApi.AssistantAsync(owner, team, "Personnel helper");
        _script.Answer("The personnel file records the start date.");
        (await owner.Browser.PostAsync($"/api/v1/assistants/{assistant}/completions", new { question = "What does the personnel file record?", stream = false })).StatusCode.Should().Be(HttpStatusCode.OK);

        // Retention and export.
        (await owner.Browser.SendAsync(HttpMethod.Put, $"/api/v1/workspaces/{team}/retention/conversations", new SetRetentionRequest(30))).StatusCode.Should().Be(HttpStatusCode.OK);
        var export = await ExportAsync(owner, team);
        (await owner.Browser.GetAsync(export.DownloadPath!)).StatusCode.Should().Be(HttpStatusCode.OK);

        // Erasure: the document, then the member, then the workspace.
        var documentBefore = await CheckAsync(administrator, "document", document, team, dataset);
        (await owner.Browser.SendAsync(HttpMethod.Delete, $"/api/v1/datasets/{dataset}/documents/{document}", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var documentAfter = await CompleteAsync(administrator, "document", document, team, dataset);
        owner.Browser.Workspace = null;
        (await owner.Browser.SendAsync(HttpMethod.Delete, $"/api/v1/workspaces/{team}/members/{member.Id}", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var workspaceBefore = await CheckAsync(administrator, "workspace", team.ToString(), team);
        (await owner.Browser.SendAsync(HttpMethod.Delete, $"/api/v1/workspaces/{team}", null)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        await Eventually.BecomesTrueAsync(
            async () => await _api.ScalarAsync("SELECT count(*) FROM audit_events WHERE action = 'workspace.deletion_completed' AND target_id = @p0", team.ToString()) > 0,
            "the deletion job records its completion",
            TimeSpan.FromMinutes(2),
            Cancellation);
        var workspaceAfter = await CompleteAsync(administrator, "workspace", team.ToString(), team);

        // The administrator's export of the whole log, and the platform's own verification of its chain.
        var exported = await (await administrator.Browser.GetAsync("/api/v1/admin/audit/export")).Content.ReadAsStringAsync(Cancellation);
        var verification = await DataLifecycleApi.ReadAsync<AuditVerification>(await administrator.Browser.GetAsync("/api/v1/admin/audit/verify"));
        var records = exported.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonSerializer.Deserialize<AuditEventResponse>(line, JsonSerializerOptions.Web)!).ToList();
        var offline = AuditChain.Verify(records);
        var tampered = AuditChain.Verify([.. records.Select((record, index) => index == records.Count / 2 ? record with { Outcome = record.Outcome == AuditRecord.Success ? AuditRecord.Failure : AuditRecord.Success } : record)]);
        var scenario = records.Where(record => record.Sequence > started).ToList();

        EvidenceOutput.Write("audit/audit-sample.jsonl", exported);
        EvidenceOutput.Write("audit/audit-verification.json", JsonSerializer.Serialize(new { platform = verification, offline, tamperedCopy = tampered, scenarioActions = ScenarioActions, records = records.Count }, _indented));
        EvidenceOutput.Write("retention/deletion-reports.json", JsonSerializer.Serialize(new { documentBefore, documentAfter, workspaceBefore, workspaceAfter }, _indented));

        verification.Intact.Should().BeTrue("the platform's verification walks an unbroken chain");
        verification.Checked.Should().Be(records.Count, "the export holds the whole log");
        offline.Should().Be(new AuditVerification(records.Count, true, null), "an auditor verifies the chain from the export alone");
        tampered.Intact.Should().BeFalse("a changed record breaks the chain");
        tampered.FirstBroken.Should().Be(records[records.Count / 2].Sequence);
        ScenarioActions.Should().BeSubsetOf(scenario.Select(record => record.Action), "each step of the scenario is audited");
        scenario.Select(record => record.Action).Where(ScenarioActions.Contains).Distinct().Should().Equal(ScenarioActions, "in the order the scenario takes them");
        scenario.Should().Contain(record => record.Action == "auth.sign_in" && record.Outcome == AuditRecord.Failure && record.Actor == null, "a refused sign-in is audited as a failure");
        scenario.Single(record => record.Action == "workspace.member_role_change").Should().BeEquivalentTo(new { Outcome = AuditRecord.Success, Workspace = (WorkspaceId?)team, Actor = (UserId?)owner.Id, TargetKind = "user", TargetId = member.Id.ToString() });
        scenario.Single(record => record.Action == "api_key.revoke").TargetId.Should().Be(key.Key.Id.ToString());
        exported.Should().NotContain(key.Secret, "no secret reaches the audit log").And.NotContain(ApiTestHost.Password);
        documentBefore.Complete.Should().BeFalse("the check finds the document before its deletion");
        documentAfter.Remnants.Should().BeEmpty(Describe(documentAfter));
        documentAfter.Checked.Should().Contain(["database", "blobs", "knowledge"]);
        workspaceBefore.Complete.Should().BeFalse("the check finds the workspace before its deletion");
        workspaceAfter.Remnants.Should().BeEmpty(Describe(workspaceAfter));
        workspaceAfter.Complete.Should().BeTrue();
    }

    private async Task<long> LastSequenceAsync() => await _api.ScalarAsync("SELECT coalesce(max(sequence), 0) FROM audit_events");

    private static async Task<WorkspaceExportResponse> ExportAsync(ApiUser user, WorkspaceId workspace)
    {
        user.Browser.Workspace = workspace;
        var export = await DataLifecycleApi.ReadAsync<WorkspaceExportResponse>(await user.Browser.PostAsync($"/api/v1/workspaces/{workspace}/exports", null));
        await Eventually.BecomesTrueAsync(
            async () => (export = await DataLifecycleApi.ReadAsync<WorkspaceExportResponse>(await user.Browser.GetAsync($"/api/v1/workspaces/{workspace}/exports/{export.OperationId}"))).Status is "succeeded" or "failed",
            "the export job writes the archive",
            TimeSpan.FromMinutes(2),
            Cancellation);
        export.Status.Should().Be("succeeded");
        return export;
    }

    private static async Task<DeletionReportResponse> CheckAsync(ApiUser administrator, string kind, string id, WorkspaceId workspace, string? dataset = null) =>
        await DataLifecycleApi.ReadAsync<DeletionReportResponse>(await administrator.Browser.GetAsync(
            $"/api/v1/admin/deletion-check?kind={kind}&id={id}&workspace={workspace}{(dataset is null ? string.Empty : "&dataset=" + dataset)}"));

    // What a deletion derived goes in the background: the check is asked until it holds, for a minute at most.
    private static async Task<DeletionReportResponse> CompleteAsync(ApiUser administrator, string kind, string id, WorkspaceId workspace, string? dataset = null)
    {
        var report = await CheckAsync(administrator, kind, id, workspace, dataset);
        for (var attempt = 0; attempt < 120 && !report.Complete; attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), Cancellation);
            report = await CheckAsync(administrator, kind, id, workspace, dataset);
        }

        return report;
    }

    private static string Describe(DeletionReportResponse report) => string.Join("; ", report.Remnants.Select(remnant => $"{remnant.Store} {remnant.Location}: {remnant.Count}"));
}

/// <summary>
/// An auditor's verification of an exported audit log, written apart from the platform's own: each record's hash is the
/// SHA-256, in lower-case hex, of the UTF-8 text joining with the unit separator (U+001F) the previous record's hash (empty
/// for the first), the sequence, the time in .NET ticks since 0001-01-01 UTC, the workspace and actor ids, the action, the
/// outcome, the target's kind and id, the client's address (each empty when absent) and the details as JSON with sorted
/// keys. <c>docs/compliance/evidence-pack.md</c> gives the same rule for a verifier in another language.
/// </summary>
internal static class AuditChain
{
    public static AuditVerification Verify(IReadOnlyList<AuditEventResponse> records)
    {
        var previous = string.Empty;
        long checkedCount = 0;
        foreach (var record in records.OrderBy(record => record.Sequence))
        {
            checkedCount++;
            if (record.Hash != HashOf(previous, record))
            {
                return new AuditVerification(checkedCount, false, record.Sequence);
            }

            previous = record.Hash;
        }

        return new AuditVerification(checkedCount, true, null);
    }

    private static string HashOf(string previous, AuditEventResponse record)
    {
        var details = JsonSerializer.Serialize(new SortedDictionary<string, string>(record.Details.ToDictionary(), StringComparer.Ordinal));
        var text = string.Join(
            '\u001f',
            previous,
            record.Sequence.ToString(CultureInfo.InvariantCulture),
            record.At.UtcTicks.ToString(CultureInfo.InvariantCulture),
            record.Workspace?.Value.ToString() ?? string.Empty,
            record.Actor?.Value.ToString() ?? string.Empty,
            record.Action,
            record.Outcome,
            record.TargetKind ?? string.Empty,
            record.TargetId ?? string.Empty,
            record.SourceAddress ?? string.Empty,
            details);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
