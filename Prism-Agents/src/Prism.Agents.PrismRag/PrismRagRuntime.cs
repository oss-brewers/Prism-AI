using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Prism.Agents.Audit;
using Prism.Agents.Diagnostics;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.PrismRag;

/// <summary>One call's access to a tenant's Prism-RAG: the routes, as the identity the design requires, and that identity. Disposed of after the
/// call, with its client.</summary>
internal sealed class PrismRagCall(PrismRagConnection connection, PrismRagIdentityKind identity, global::PrismRag.Client.PrismRagClient client, PrismRagApi api) : IDisposable
{
    public PrismRagConnection Connection { get; } = connection;

    public PrismRagIdentityKind Identity { get; } = identity;

    public PrismRagApi Api { get; } = api;

    public void Dispose() => client.Dispose();
}

/// <summary>What a retrieval was, for its span, its metrics and its audit record (design 07, section 6.9; CTX-11).</summary>
internal sealed record RetrievalFacts
{
    public required TenantId Tenant { get; init; }

    public RunId? Run { get; init; }

    public int? Step { get; init; }

    public string? Agent { get; init; }

    public UserId? User { get; init; }

    /// <summary>What retrieved: <c>provider</c>, <c>memory</c>, or the tool's name.</summary>
    public required string Origin { get; init; }

    public required IReadOnlyList<string> Datasets { get; init; }

    public string? Query { get; init; }
}

/// <summary>The services of the Prism-RAG connection that its providers and tools share (design 07, sections 6.2, 6.3 and 6.9): the tenant's
/// connection, read from its settings for each call; the identity of a call; and the span, the metrics and the <c>knowledge.retrieve</c> audit
/// record of each retrieval, which carry no query text and no passage unless content capture is on, and then only after the redactor.</summary>
internal sealed class PrismRagRuntime
{
    /// <summary>The name of a retrieval's identity on its span and its audit record: <c>user</c> or <c>tenant_key</c>.</summary>
    public static string IdentityName(PrismRagIdentityKind identity) => identity == PrismRagIdentityKind.User ? "user" : "tenant_key";

    private static readonly Meter SharedMeter = new(PrismAgentsTelemetry.Name, PrismAgentsTelemetry.Version);

    private readonly IServiceProvider _services;
    private readonly ILogger _logger;
    private readonly Counter<long> _calls;
    private readonly Counter<long> _passages;
    private readonly Histogram<double> _duration;

    public PrismRagRuntime(IServiceProvider services, PrismRagClientFactory clients, IOptions<PrismRagOptions> options, TimeProvider time)
    {
        _services = services;
        Clients = clients;
        Options = options;
        Time = time;
        _logger = services.GetService<ILoggerFactory>()?.CreateLogger<PrismRagRuntime>() ?? (ILogger)NullLogger.Instance;
        var meter = services.GetService<IMeterFactory>()?.Create(PrismAgentsTelemetry.Name, PrismAgentsTelemetry.Version) ?? SharedMeter;
        _calls = meter.CreateCounter<long>(PrismRagTelemetry.Calls, "{retrieval}", "Retrievals from Prism-RAG, by origin and outcome.");
        _passages = meter.CreateCounter<long>(PrismRagTelemetry.Passages, "{passage}", "Passages retrieved from Prism-RAG that reached the model, by origin.");
        _duration = meter.CreateHistogram<double>(PrismRagTelemetry.Duration, "s", "The duration of a retrieval from Prism-RAG, in seconds, by origin.");
    }

    public PrismRagClientFactory Clients { get; }

    public IOptions<PrismRagOptions> Options { get; }

    public TimeProvider Time { get; }

    /// <summary>The tenant's connection, from its settings now; null when it has none.</summary>
    public async ValueTask<PrismRagConnection?> ConnectionAsync(TenantId tenant, CancellationToken ct)
    {
        var settings = await _services.GetRequiredService<ITenantStore>().ReadSettingsAsync(tenant, null, ct);
        return PrismRagConnection.From(tenant, settings?.Settings.PrismRag, settings?.Version ?? 0);
    }

    /// <summary>Opens a call of a run, as the identity the design requires (design 07, section 6.3; CTX-5): the user's token from the run's
    /// request, or else from the host's <see cref="IUserTokenProvider"/>; with no token, the tenant's API key only for a run with no user, where
    /// both the tenant and the agent allow it. A run that has a user and no token is refused: it never falls back to the tenant's key, which could
    /// see more than the user may.</summary>
    public async ValueTask<PrismRagCall> OpenAsync(PrismRagConnection connection, RunId run, UserId? user, bool agentAllowsServiceIdentity, TimeSpan timeout, CancellationToken ct)
    {
        var token = _services.GetService<IRunTokens>()?.Find(connection.Tenant, run, PrismRagConnection.Audience);
        if (token is null && user is { } asking && _services.GetService<IUserTokenProvider>() is { } provider)
        {
            token = await provider.GetTokenAsync(connection.Tenant, new RunPrincipal(asking), PrismRagConnection.Audience, ct);
        }

        if (!string.IsNullOrWhiteSpace(token))
        {
            return Open(connection, PrismRagIdentityKind.User, Clients.CreateForUser(connection, token), timeout);
        }

        if (user is not null)
        {
            throw new KnowledgeUnavailableException(KnowledgeFailureCause.Refused,
                $"The run's user has no Prism-RAG token, from the request or the host's token provider; retrieval runs as the user and never falls back to the tenant's key.");
        }

        if (!connection.AllowServiceIdentity || !agentAllowsServiceIdentity || connection.Credential is null)
        {
            throw new KnowledgeUnavailableException(KnowledgeFailureCause.Refused,
                "A run with no user token retrieves under the tenant's API key only where the tenant's settings and the agent's definition both allow it, and the tenant names a credential.");
        }

        return Open(connection, PrismRagIdentityKind.TenantKey, await Clients.CreateForTenantAsync(connection, ct), timeout);
    }

    /// <summary>Opens a call as the tenant, for an operation that belongs to no run, such as erasing a user's memory.</summary>
    public async ValueTask<PrismRagCall> OpenAsTenantAsync(PrismRagConnection connection, CancellationToken ct) =>
        Open(connection, PrismRagIdentityKind.TenantKey, await Clients.CreateForTenantAsync(connection, ct), connection.Timeout ?? Options.Value.Timeout);

    private PrismRagCall Open(PrismRagConnection connection, PrismRagIdentityKind identity, global::PrismRag.Client.PrismRagClient client, TimeSpan timeout) =>
        new(connection, identity, client, new PrismRagApi(client, connection.Timeout is { } tenant && tenant < timeout ? tenant : timeout, Time));

    /// <summary>Starts the span of a retrieval, beneath the current one, with the tenant, the run, the datasets and the query when content is
    /// captured.</summary>
    public Activity? StartSpan(RetrievalFacts facts, bool capture)
    {
        var span = PrismAgentsTelemetry.ActivitySource.StartActivity(PrismAgentsTelemetryNames.Spans.Retrieval, ActivityKind.Client);
        if (span is null)
        {
            return null;
        }

        span.SetTag(PrismAgentsTelemetryNames.Attributes.TenantId, facts.Tenant.Value);
        if (facts.Run is { } run)
        {
            span.SetTag(PrismAgentsTelemetryNames.Attributes.RunId, run.Value);
        }

        if (facts.Step is { } step)
        {
            span.SetTag(PrismAgentsTelemetryNames.Attributes.Step, step);
        }

        span.SetTag(PrismRagTelemetry.Origin, facts.Origin);
        span.SetTag(PrismRagTelemetry.Datasets, facts.Datasets.ToArray());
        if (capture && facts.Query is { } query && Redact(query, facts.Tenant) is { } redacted)
        {
            span.SetTag(PrismRagTelemetry.QueryContent, redacted);
        }

        return span;
    }

    /// <summary>Whether content may reach the spans of the tenant: the deployment's switch and the tenant's both on.</summary>
    public async ValueTask<bool> CapturesAsync(TenantId tenant, CancellationToken ct)
    {
        if (_services.GetService<IOptions<PrismAgentsOptions>>()?.Value.Telemetry.CaptureContent != true)
        {
            return false;
        }

        var settings = await _services.GetRequiredService<ITenantStore>().ReadSettingsAsync(tenant, null, ct);
        return settings?.Settings.CaptureContent == true;
    }

    /// <summary>Ends a retrieval: its span's outcome and count, its metrics, and its audit record, <c>knowledge.retrieve</c>, with who, which
    /// datasets, how many passages, the outcome and the hash of the query; never the query or a passage.</summary>
    public async ValueTask EndAsync(RetrievalFacts facts, Activity? span, long started, PrismRagIdentityKind? identity, int passages, KnowledgeUnavailableException? failure,
        string? capturedPassages, CancellationToken ct)
    {
        var outcome = failure is null ? "succeeded" : KnowledgeUnavailableException.CauseName(failure.Cause);
        var elapsed = Time.GetElapsedTime(started);
        if (span is not null)
        {
            span.SetTag(PrismRagTelemetry.Identity, identity is { } kind ? IdentityName(kind) : "none");
            span.SetTag(PrismRagTelemetry.PassageCount, passages);
            span.SetTag(PrismRagTelemetry.Outcome, outcome);
            if (capturedPassages is not null && Redact(capturedPassages, facts.Tenant) is { } redacted)
            {
                span.SetTag(PrismRagTelemetry.PassageContent, redacted);
            }

            if (failure is not null)
            {
                span.SetTag(PrismAgentsTelemetryNames.Attributes.ErrorCode, AgentErrorCodes.KnowledgeUnavailable);
                span.SetStatus(ActivityStatusCode.Error, outcome);
            }

            span.Dispose();
        }

        var tags = new TagList
        {
            { PrismAgentsTelemetryNames.Attributes.TenantId, facts.Tenant.Value },
            { PrismRagTelemetry.Origin, facts.Origin },
            { PrismRagTelemetry.Outcome, outcome },
        };
        _calls.Add(1, tags);
        _passages.Add(passages, new TagList { { PrismAgentsTelemetryNames.Attributes.TenantId, facts.Tenant.Value }, { PrismRagTelemetry.Origin, facts.Origin } });
        _duration.Record(elapsed.TotalSeconds, new TagList { { PrismAgentsTelemetryNames.Attributes.TenantId, facts.Tenant.Value }, { PrismRagTelemetry.Origin, facts.Origin } });

        if (_services.GetService<IAuditWriter>() is not { } audit)
        {
            return;
        }

        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["identity"] = identity is { } who ? IdentityName(who) : "none",
            ["origin"] = facts.Origin,
            ["datasets"] = string.Join(',', facts.Datasets),
            ["passages"] = passages.ToString(CultureInfo.InvariantCulture),
            ["duration_ms"] = ((long)elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture),
        };
        if (facts.Query is { } query)
        {
            details["query_sha256"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(query)));
        }

        if (facts.Step is { } step)
        {
            details["step"] = step.ToString(CultureInfo.InvariantCulture);
        }

        if (failure is not null)
        {
            details["cause"] = outcome;
        }

        await audit.WriteAsync(facts.Tenant, new AuditRecordDraft
        {
            ActorKind = facts.User is null ? "agent" : "user",
            ActorId = facts.User?.Value ?? facts.Agent ?? "prism-rag",
            Action = AuditActions.KnowledgeRetrieve,
            TargetKind = "datasets",
            TargetId = facts.Datasets.Count == 0 ? "-" : string.Join(',', facts.Datasets),
            Outcome = failure is null ? "succeeded" : "failed",
            Run = facts.Run,
            Details = details,
            At = Time.GetUtcNow(),
        }, ct);
    }

    /// <summary>Logs a failure of retrieval, with its cause and no content.</summary>
    public void LogFailure(RetrievalFacts facts, KnowledgeUnavailableException failure) =>
        _logger.LogWarning(failure, "Retrieval from Prism-RAG by {Origin} for the tenant {Tenant} failed: {Cause}.", facts.Origin, facts.Tenant, KnowledgeUnavailableException.CauseName(failure.Cause));

    // Content for a span, after the redactor with the purpose Telemetry; withheld when the redactor fails (design 09, section 9).
    private string? Redact(string text, TenantId tenant)
    {
        if (_services.GetService<IRedactor>() is not { } redactor)
        {
            return text;
        }

        try
        {
            return redactor.Redact(text, new RedactionContext(RedactionPurpose.Telemetry, tenant));
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            _logger.LogWarning("The redactor failed on retrieval content for the tenant {Tenant}; the content is withheld from the span.", tenant);
            return null;
        }
    }
}

/// <summary>The names of the Prism-RAG connection's attributes and instruments (design 07, section 6.9; design 11, section 3): the suite's
/// prefixes, beside the span <c>prism.agents.retrieval</c> of <see cref="PrismAgentsTelemetryNames.Spans"/>.</summary>
public static class PrismRagTelemetry
{
    /// <summary>Retrievals, by tenant, origin and outcome.</summary>
    public const string Calls = "prism.agents.retrieval.calls";

    /// <summary>Passages that reached the model, by tenant and origin.</summary>
    public const string Passages = "prism.agents.retrieval.passages";

    /// <summary>The duration of a retrieval, in seconds, by tenant and origin.</summary>
    public const string Duration = "prism.agents.retrieval.duration";

    /// <summary>What retrieved: <c>provider</c>, <c>memory</c> or a tool's name.</summary>
    public const string Origin = "prism.retrieval.origin";

    /// <summary>The datasets searched.</summary>
    public const string Datasets = "prism.retrieval.datasets";

    /// <summary>The identity of the call: <c>user</c>, <c>tenant_key</c> or <c>none</c>.</summary>
    public const string Identity = "prism.retrieval.identity";

    /// <summary>The number of passages that reached the model.</summary>
    public const string PassageCount = "prism.retrieval.passages";

    /// <summary>The outcome: <c>succeeded</c>, <c>timeout</c>, <c>refused</c> or <c>unavailable</c>.</summary>
    public const string Outcome = "prism.retrieval.outcome";

    /// <summary>The query, only when content capture is on, after the redactor.</summary>
    public const string QueryContent = "prism.content.query";

    /// <summary>The passages, only when content capture is on, after the redactor.</summary>
    public const string PassageContent = "prism.content.passages";
}
