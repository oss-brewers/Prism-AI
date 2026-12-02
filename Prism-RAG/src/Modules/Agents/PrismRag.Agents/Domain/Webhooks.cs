using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Domain;

/// <summary>
/// A webhook that starts an agent (FR-AGT-051): a path token, the methods it takes, its security scheme and the reference
/// of its secret in the secret store, an IP allow-list, a schema of the body, a response mode and a body limit.
/// </summary>
internal sealed class AgentWebhook : IWorkspaceOwned
{
    public AgentWebhook(Guid id, WorkspaceId workspaceId, AgentId agentId, string pathToken, string security, UserId createdBy, DateTimeOffset now)
    {
        Id = id;
        WorkspaceId = workspaceId;
        AgentId = agentId;
        PathToken = pathToken;
        Security = security;
        CreatedBy = createdBy;
        CreatedAt = Agent.Stored(now);
        RotatedAt = CreatedAt;
    }

    private AgentWebhook()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public AgentId AgentId { get; private set; }

    /// <summary>The random part of its path, which names it; a call to another is a call to none.</summary>
    public string PathToken { get; private set; } = string.Empty;

    /// <summary>The methods it takes, a JSON array.</summary>
    public string Methods { get; set; } = """["POST"]""";

    public string Security { get; private set; } = string.Empty;

    public string? Header { get; set; }

    public string? Username { get; set; }

    public int ToleranceSeconds { get; set; } = 300;

    public string? Issuer { get; set; }

    public string? Audience { get; set; }

    /// <summary>The reference of its secret in the secret store; null for the scheme none.</summary>
    public string? SecretRef { get; private set; }

    /// <summary>The addresses and ranges calls may come from, a JSON array; empty for any.</summary>
    public string IpAllowList { get; set; } = "[]";

    /// <summary>The schema the body must meet, a JSON object; null for any JSON body.</summary>
    public string? Schema { get; set; }

    public string ResponseMode { get; set; } = "accepted";

    public int BodyLimitBytes { get; set; } = 1024 * 1024;

    public int FinalTimeoutSeconds { get; set; } = 30;

    public UserId CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset RotatedAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>A new secret, by its reference; the old reference is returned so that its secret can be deleted.</summary>
    public string? Rotate(string? secretRef, DateTimeOffset now)
    {
        var old = SecretRef;
        SecretRef = secretRef;
        RotatedAt = Agent.Stored(now);
        return old;
    }

    /// <summary>Stops it: a call to it is a call to none from then on.</summary>
    public void Revoke(DateTimeOffset now) => RevokedAt ??= Agent.Stored(now);
}

/// <summary>A call of a webhook, kept in the monthly partitions of <c>webhook_calls</c> for 30 days.</summary>
[PrismRag.Infrastructure.Persistence.AppendOnlyRow]
internal sealed class WebhookCall : IWorkspaceOwned
{
    public WebhookCall(WorkspaceId workspaceId, Guid webhookId, DateTimeOffset at, string method, string source, int status, string outcome, RunId? runId, long latencyMs)
    {
        WorkspaceId = workspaceId;
        WebhookId = webhookId;
        At = Agent.Stored(at);
        Method = method;
        Source = source;
        Status = status;
        Outcome = outcome;
        RunId = runId;
        LatencyMs = latencyMs;
    }

    private WebhookCall()
    {
    }

    public long Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public Guid WebhookId { get; private set; }

    public DateTimeOffset At { get; private set; }

    public string Method { get; private set; } = string.Empty;

    public string Source { get; private set; } = string.Empty;

    public int Status { get; private set; }

    public string Outcome { get; private set; } = string.Empty;

    public RunId? RunId { get; private set; }

    public long LatencyMs { get; private set; }
}

/// <summary>The outcomes a webhook call is logged with.</summary>
internal static class WebhookOutcomes
{
    public const string Accepted = "accepted";

    public const string Completed = "completed";

    public const string Unauthorized = "unauthorized";

    public const string Invalid = "invalid";

    public const string Refused = "refused";

    public const string Failed = "failed";
}
