namespace Prism.Agents.Security;

/// <summary>The permissions of design 09, section 6 (SEC-10), that <see cref="IPermissionAuthorizer"/> is asked about.</summary>
public static class Permissions
{
    /// <summary>Start a run through the server package.</summary>
    public const string RunsStart = "runs.start";

    /// <summary>Read a run's record and its events.</summary>
    public const string RunsRead = "runs.read";

    /// <summary>Read the content of a run: its output, messages, tool arguments and results, files, a reconstructed step.</summary>
    public const string RunsReadContent = "runs.read_content";

    /// <summary>Read runs across tenants, through <c>IManagementReader</c>.</summary>
    public const string RunsReadAllTenants = "runs.read_all_tenants";

    /// <summary>Cancel a run.</summary>
    public const string RunsCancel = "runs.cancel";

    /// <summary>Suspend a run and resume it.</summary>
    public const string RunsSuspend = "runs.suspend";

    /// <summary>Answer a question a run asked.</summary>
    public const string RunsAnswer = "runs.answer";

    /// <summary>Decide an approval.</summary>
    public const string ApprovalsDecide = "approvals.decide";

    /// <summary>Continue a session that belongs to another user of the tenant.</summary>
    public const string SessionsContinueAny = "sessions.continue_any";

    /// <summary>Read a tenant's settings and quotas.</summary>
    public const string SettingsRead = "settings.read";

    /// <summary>Change a tenant's settings and quotas.</summary>
    public const string SettingsWrite = "settings.write";

    /// <summary>Change approval overrides and guardrail policy.</summary>
    public const string PolicyWrite = "policy.write";

    /// <summary>Delete a run, a session or a user's memory.</summary>
    public const string DataDelete = "data.delete";

    /// <summary>Create, suspend, resume and delete a tenant.</summary>
    public const string TenantsManage = "tenants.manage";

    /// <summary>Export a tenant.</summary>
    public const string TenantsExport = "tenants.export";

    /// <summary>Read audit records.</summary>
    public const string AuditRead = "audit.read";

    /// <summary>Export audit records.</summary>
    public const string AuditExport = "audit.export";

    /// <summary>Verify the audit chain.</summary>
    public const string AuditVerify = "audit.verify";
}
