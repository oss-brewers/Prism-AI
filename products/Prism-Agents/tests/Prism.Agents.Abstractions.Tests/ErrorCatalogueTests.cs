using System.Reflection;
using System.Text;

namespace Prism.Agents.Abstractions.Tests;

/// <summary>WP-0.3: the catalogue of error codes (design 01, section 8; EXT-6). <c>Snapshots/error-catalogue.txt</c> is the committed
/// snapshot: a changed code, kind or retry flag fails until the snapshot is reviewed and updated (set <c>PRISM_UPDATE_SNAPSHOTS=1</c>).
/// <c>Snapshots/error-codes.shipped.txt</c> lists every code that has shipped, and a code may never leave it.</summary>
[Trait("Category", "Unit")]
public sealed class ErrorCatalogueTests
{
    private static readonly string[] Codes = typeof(AgentErrorCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToArray();

    [Fact]
    public void Every_code_is_unique()
    {
        Codes.Should().OnlyHaveUniqueItems();
        AgentErrorCatalogue.All.Select(e => e.Code).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Every_constant_is_in_the_catalogue_and_every_entry_is_a_constant()
    {
        AgentErrorCatalogue.All.Select(e => e.Code).Should().BeEquivalentTo(Codes);
    }

    [Fact]
    public void Every_code_has_a_kind_a_default_message_and_the_form_of_area_dot_name()
    {
        foreach (var entry in AgentErrorCatalogue.All)
        {
            Enum.IsDefined(entry.Kind).Should().BeTrue(entry.Code);
            entry.DefaultMessage.Should().NotBeNullOrWhiteSpace().And.EndWith(".", entry.Code);
            entry.Code.Should().MatchRegex("^[a-z]+(\\.[a-z_]+)?$");
        }
    }

    [Fact]
    public void The_codes_of_design_01_section_8_are_all_present()
    {
        string[] design =
        [
            "tenant.unresolved", "tenant.suspended", "tenant.unavailable", "tenant.not_found", "tenant.deleting",
            "agent.unknown", "agent.model_unknown", "agent.version_conflict", "agent.version_unavailable", "agent.target_unknown",
            "model.capability_missing", "model.auth_failed", "model.rate_limited", "model.timeout", "model.unavailable", "model.bad_request", "model.bad_response",
            "model.unknown", "connection.unknown", "route.unknown", "model.not_permitted", "endpoint.blocked", "gateway.unavailable",
            "tool.invalid", "tool.risk_missing", "tool.not_available", "tool.arguments_invalid", "tool.failed", "tool.approval_unavailable",
            "policy.not_permitted", "policy.denied", "policy.unavailable", "settings.exceeds_deployment", "settings.version_conflict",
            "approval.rule_invalid", "approval.expired", "approval.decision_refused",
            "limits.invalid", "limits.above_ceiling", "limits.cost_unpriced", "quota.exceeded", "quota.exhausted",
            "run.idempotency_conflict", "run.not_found", "run.not_waiting", "run.already_answered", "run.not_suspended", "run.already_ended", "run.not_ended", "run.step_limit",
            "run.token_budget", "run.cost_budget", "run.time_limit", "run.loop_detected", "run.cancelled", "run.depth_limit", "run.agent_limit",
            "guardrail.blocked", "guardrail.unavailable", "hook.vetoed",
            "output.invalid", "context.window_exceeded", "knowledge.unavailable", "context.strategy_rejected", "context.integrity_violated",
            "session.busy", "session.expired", "session.format_unsupported",
            "sandbox.unavailable", "sandbox.isolation_too_low", "sandbox.image_not_pinned", "sandbox.control_unavailable", "file.corrupt",
            "file.limit_exceeded", "file.media_type_not_allowed",
            "auth.forbidden", "outbound.blocked", "redaction.failed", "content.key_unavailable", "content.corrupt",
            "host.start_refused", "host.lost", "host.retries_exhausted", "checkpoint.unsupported", "checkpoint.corrupt", "store.unavailable",
            "request.invalid", "request.too_large", "request.stream_limit", "file.not_found", "host.not_supported", "host.erase_failed",
        ];
        Codes.Should().Contain(design);
        Codes.Except(design).Should().BeEquivalentTo(["unexpected", "configuration.invalid"], "the two codes the implementation added are logged in STATUS.md");
    }

    [Fact]
    public void The_catalogue_matches_the_committed_snapshot()
    {
        var current = new StringBuilder();
        foreach (var entry in AgentErrorCatalogue.All)
        {
            current.Append($"{entry.Code} | {entry.Kind} | {(entry.Retryable ? "retryable" : "final")}\n");
        }

        var path = SnapshotPath("error-catalogue.txt");
        if (Environment.GetEnvironmentVariable("PRISM_UPDATE_SNAPSHOTS") == "1")
        {
            File.WriteAllText(SourcePath("error-catalogue.txt"), current.ToString());
            return;
        }

        File.ReadAllText(path).ReplaceLineEndings("\n").Should().Be(current.ToString(), "the catalogue is a public contract: review the change, then update the snapshot");
    }

    [Fact]
    public void No_code_is_removed_between_versions()
    {
        var shipped = File.ReadAllLines(SnapshotPath("error-codes.shipped.txt")).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'));
        Codes.Should().Contain(shipped, "a code that has shipped is never removed or renamed within a major version (design 01, section 8)");
    }

    [Fact]
    public void Create_takes_the_kind_and_retry_flag_of_the_code_and_its_default_message()
    {
        var error = AgentErrorCatalogue.Create(AgentErrorCodes.ModelRateLimited, retryAfter: TimeSpan.FromSeconds(3));
        error.Kind.Should().Be(ErrorKind.RateLimited);
        error.Retryable.Should().BeTrue();
        error.RetryAfter.Should().Be(TimeSpan.FromSeconds(3));
        error.Message.Should().Be(AgentErrorCatalogue.Get(AgentErrorCodes.ModelRateLimited).DefaultMessage);
        AgentErrorCatalogue.Create(AgentErrorCodes.RunStepLimit, "Stopped at 25 steps.").Message.Should().Be("Stopped at 25 steps.");
        AgentErrorCatalogue.Create(AgentErrorCodes.RunStepLimit, " ").Message.Should().Be("The run reached its step limit.");
    }

    [Fact]
    public void An_unknown_code_is_refused()
    {
        var act = () => AgentErrorCatalogue.Get("no.such_code");
        act.Should().Throw<ArgumentException>().WithMessage("'no.such_code' is not a code of the error catalogue.*");
        AgentErrorCatalogue.TryGet(null!, out var none).Should().BeFalse();
        none.Should().BeNull();
    }

    private static string SnapshotPath(string name) => Path.Combine(AppContext.BaseDirectory, "Snapshots", name);

    private static string SourcePath(string name, [System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "Snapshots", name);
}
