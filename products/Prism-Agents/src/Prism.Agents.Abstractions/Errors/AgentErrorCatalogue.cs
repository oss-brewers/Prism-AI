using System.Collections.Frozen;

namespace Prism.Agents;

/// <summary>The catalogue of error codes (design 01, section 8; EXT-6): every code of <see cref="AgentErrorCodes"/>, with its kind,
/// whether a retry can succeed, and a default message. A test holds it to a committed snapshot, so that no code is removed or changed
/// unnoticed.</summary>
public static class AgentErrorCatalogue
{
    private static readonly AgentErrorDescriptor[] Entries =
    [
        new(AgentErrorCodes.Unexpected, ErrorKind.Unexpected, false, "An unexpected error occurred. Its cause is in the log of the host."),
        new(AgentErrorCodes.ConfigurationInvalid, ErrorKind.Validation, false, "The configuration is not valid."),
        new(AgentErrorCodes.TenantUnresolved, ErrorKind.Forbidden, false, "The tenant of the call could not be resolved."),
        new(AgentErrorCodes.TenantSuspended, ErrorKind.Forbidden, false, "The tenant is suspended."),
        new(AgentErrorCodes.TenantUnavailable, ErrorKind.DependencyFailed, true, "The tenant's settings could not be read."),
        new(AgentErrorCodes.TenantNotFound, ErrorKind.NotFound, false, "The tenant does not exist."),
        new(AgentErrorCodes.TenantDeleting, ErrorKind.Conflict, false, "The tenant's deletion has started, or is not in a state that allows the operation."),
        new(AgentErrorCodes.AgentUnknown, ErrorKind.NotFound, false, "No agent of that name is registered."),
        new(AgentErrorCodes.AgentModelUnknown, ErrorKind.Validation, false, "The agent names a model that the gateway does not know."),
        new(AgentErrorCodes.AgentVersionConflict, ErrorKind.Conflict, false, "A version of the agent with this number is registered with another configuration."),
        new(AgentErrorCodes.AgentVersionUnavailable, ErrorKind.Unprocessable, false, "The version of the agent that the run started with is not available."),
        new(AgentErrorCodes.AgentTargetUnknown, ErrorKind.Validation, false, "The agent names a handoff or delegation target that is not registered."),
        new(AgentErrorCodes.ModelCapabilityMissing, ErrorKind.Unprocessable, false, "The model lacks a capability that the agent needs."),
        new(AgentErrorCodes.ModelAuthFailed, ErrorKind.DependencyFailed, false, "The model provider refused the credential."),
        new(AgentErrorCodes.ModelRateLimited, ErrorKind.RateLimited, true, "The model provider refused the call for load."),
        new(AgentErrorCodes.ModelTimeout, ErrorKind.DependencyFailed, true, "The model did not answer in time."),
        new(AgentErrorCodes.ModelUnavailable, ErrorKind.DependencyFailed, true, "The model could not be reached."),
        new(AgentErrorCodes.ModelBadRequest, ErrorKind.Unprocessable, false, "The model provider rejected the request."),
        new(AgentErrorCodes.ModelBadResponse, ErrorKind.DependencyFailed, true, "The model's response could not be used."),
        new(AgentErrorCodes.ModelUnknown, ErrorKind.NotFound, false, "The model is unknown to the tenant."),
        new(AgentErrorCodes.ConnectionUnknown, ErrorKind.NotFound, false, "The model's connection is unknown to the tenant."),
        new(AgentErrorCodes.RouteUnknown, ErrorKind.NotFound, false, "The model route is unknown to the tenant."),
        new(AgentErrorCodes.ModelNotPermitted, ErrorKind.PolicyDenied, false, "The tenant may not use the model or its connection."),
        new(AgentErrorCodes.EndpointBlocked, ErrorKind.PolicyDenied, false, "A model endpoint that the tenant supplied did not pass the outbound guard."),
        new(AgentErrorCodes.GatewayUnavailable, ErrorKind.DependencyFailed, true, "Prism Gateway could not evaluate a check."),
        new(AgentErrorCodes.ToolInvalid, ErrorKind.Validation, false, "A tool's definition is not valid."),
        new(AgentErrorCodes.ToolRiskMissing, ErrorKind.Validation, false, "A tool has no risk class."),
        new(AgentErrorCodes.ToolNotAvailable, ErrorKind.Unprocessable, false, "The tool is not available to this agent or tenant."),
        new(AgentErrorCodes.ToolArgumentsInvalid, ErrorKind.Validation, false, "The arguments of a tool call do not match the tool's schema."),
        new(AgentErrorCodes.ToolFailed, ErrorKind.DependencyFailed, false, "A tool failed."),
        new(AgentErrorCodes.ToolApprovalUnavailable, ErrorKind.Validation, false, "A tool needs approval, and no approval can be obtained."),
        new(AgentErrorCodes.PolicyNotPermitted, ErrorKind.PolicyDenied, false, "The tenant's policy does not permit this."),
        new(AgentErrorCodes.PolicyDenied, ErrorKind.PolicyDenied, false, "A policy denied this."),
        new(AgentErrorCodes.PolicyUnavailable, ErrorKind.DependencyFailed, true, "A policy could not be evaluated."),
        new(AgentErrorCodes.SettingsExceedsDeployment, ErrorKind.Validation, false, "A tenant's settings would widen what the deployment allows."),
        new(AgentErrorCodes.SettingsVersionConflict, ErrorKind.Conflict, false, "The tenant's settings were changed since they were read."),
        new(AgentErrorCodes.ApprovalRuleInvalid, ErrorKind.Validation, false, "An approval rule is not valid."),
        new(AgentErrorCodes.ApprovalExpired, ErrorKind.PolicyDenied, false, "The approval request expired."),
        new(AgentErrorCodes.ApprovalDecisionRefused, ErrorKind.Forbidden, false, "The approver rules do not admit this decision."),
        new(AgentErrorCodes.LimitsInvalid, ErrorKind.Validation, false, "A limit is not positive and finite."),
        new(AgentErrorCodes.LimitsAboveCeiling, ErrorKind.Validation, false, "A limit is above its ceiling."),
        new(AgentErrorCodes.LimitsCostUnpriced, ErrorKind.Validation, false, "A cost budget is set for a model that has no price."),
        new(AgentErrorCodes.QuotaExceeded, ErrorKind.LimitExceeded, true, "A quota of the tenant is reached for now."),
        new(AgentErrorCodes.QuotaExhausted, ErrorKind.LimitExceeded, false, "A quota of the tenant is used up for its period."),
        new(AgentErrorCodes.RunIdempotencyConflict, ErrorKind.Conflict, false, "The idempotency key was used for another request."),
        new(AgentErrorCodes.RunNotFound, ErrorKind.NotFound, false, "The tenant has no such run."),
        new(AgentErrorCodes.RunNotWaiting, ErrorKind.Conflict, false, "The run is not waiting for this answer."),
        new(AgentErrorCodes.RunAlreadyAnswered, ErrorKind.Conflict, false, "The request has already been answered or decided."),
        new(AgentErrorCodes.RunNotSuspended, ErrorKind.Conflict, false, "The run is not suspended."),
        new(AgentErrorCodes.RunAlreadyEnded, ErrorKind.Conflict, false, "The run has already ended."),
        new(AgentErrorCodes.RunNotEnded, ErrorKind.Conflict, false, "The run has not ended."),
        new(AgentErrorCodes.RunStepLimit, ErrorKind.LimitExceeded, false, "The run reached its step limit."),
        new(AgentErrorCodes.RunTokenBudget, ErrorKind.LimitExceeded, false, "The run reached its token budget."),
        new(AgentErrorCodes.RunCostBudget, ErrorKind.LimitExceeded, false, "The run reached its cost budget."),
        new(AgentErrorCodes.RunTimeLimit, ErrorKind.LimitExceeded, false, "The run reached its time limit."),
        new(AgentErrorCodes.RunLoopDetected, ErrorKind.LimitExceeded, false, "The run called the same tool with the same arguments too many times in a row."),
        new(AgentErrorCodes.RunCancelled, ErrorKind.Cancelled, false, "The run was cancelled."),
        new(AgentErrorCodes.RunDepthLimit, ErrorKind.LimitExceeded, false, "A child run would be deeper in its tree than the root's MaxDepth allows."),
        new(AgentErrorCodes.RunAgentLimit, ErrorKind.LimitExceeded, false, "A child run would bring its tree above the root's MaxAgents."),
        new(AgentErrorCodes.GuardrailBlocked, ErrorKind.PolicyDenied, false, "A guardrail blocked the content."),
        new(AgentErrorCodes.GuardrailUnavailable, ErrorKind.DependencyFailed, true, "A guardrail could not be evaluated."),
        new(AgentErrorCodes.HookVetoed, ErrorKind.PolicyDenied, false, "A hook vetoed the operation."),
        new(AgentErrorCodes.OutputInvalid, ErrorKind.Unprocessable, false, "The output did not match its schema."),
        new(AgentErrorCodes.ContextWindowExceeded, ErrorKind.LimitExceeded, false, "The context does not fit the model's window."),
        new(AgentErrorCodes.KnowledgeUnavailable, ErrorKind.DependencyFailed, true, "The knowledge source could not be reached."),
        new(AgentErrorCodes.ContextStrategyRejected, ErrorKind.Unexpected, false, "A context strategy broke the history; the window strategy was applied in its place."),
        new(AgentErrorCodes.ContextIntegrityViolated, ErrorKind.Unexpected, false, "The history would separate a tool call from its result or lose the latest user message."),
        new(AgentErrorCodes.SessionBusy, ErrorKind.Conflict, true, "Another run is advancing the session."),
        new(AgentErrorCodes.SessionExpired, ErrorKind.Unprocessable, false, "The session has expired and cannot be continued."),
        new(AgentErrorCodes.SessionFormatUnsupported, ErrorKind.Unprocessable, false, "A message of the session was written in a format this release cannot read."),
        new(AgentErrorCodes.SandboxUnavailable, ErrorKind.DependencyFailed, true, "The sandbox could not be reached."),
        new(AgentErrorCodes.SandboxIsolationTooLow, ErrorKind.Validation, false, "The sandbox's isolation level is below the minimum."),
        new(AgentErrorCodes.SandboxImageNotPinned, ErrorKind.Validation, false, "The sandbox image is not pinned by digest."),
        new(AgentErrorCodes.SandboxControlUnavailable, ErrorKind.Unprocessable, false, "The sandbox provider lacks a control that the request needs."),
        new(AgentErrorCodes.FileCorrupt, ErrorKind.Unprocessable, false, "A stored file failed its checksum."),
        new(AgentErrorCodes.FileLimitExceeded, ErrorKind.LimitExceeded, false, "The file is larger than a limit allows."),
        new(AgentErrorCodes.FileMediaTypeNotAllowed, ErrorKind.PolicyDenied, false, "The file's media type is not allowed."),
        new(AgentErrorCodes.AuthForbidden, ErrorKind.Forbidden, false, "The caller lacks the permission for this operation."),
        new(AgentErrorCodes.OutboundBlocked, ErrorKind.PolicyDenied, false, "The outbound guard blocked the address."),
        new(AgentErrorCodes.RedactionFailed, ErrorKind.DependencyFailed, false, "The redactor failed, and the content was not stored."),
        new(AgentErrorCodes.ContentKeyUnavailable, ErrorKind.DependencyFailed, false, "The key of the content is not available."),
        new(AgentErrorCodes.ContentCorrupt, ErrorKind.Unprocessable, false, "Stored content failed its authentication."),
        new(AgentErrorCodes.HostStartRefused, ErrorKind.Unprocessable, false, "The run host refused to start the run."),
        new(AgentErrorCodes.HostLost, ErrorKind.DependencyFailed, true, "The run host lost the run."),
        new(AgentErrorCodes.HostRetriesExhausted, ErrorKind.DependencyFailed, false, "The run host gave up after its retries."),
        new(AgentErrorCodes.HostEraseFailed, ErrorKind.DependencyFailed, true, "The run host did not erase what it holds of the run or the tenant."),
        new(AgentErrorCodes.CheckpointUnsupported, ErrorKind.Unprocessable, false, "The checkpoint was written by a format this release cannot read."),
        new(AgentErrorCodes.CheckpointCorrupt, ErrorKind.Unprocessable, false, "The checkpoint is corrupt."),
        new(AgentErrorCodes.StoreUnavailable, ErrorKind.DependencyFailed, true, "The store could not be reached."),
        new(AgentErrorCodes.RequestInvalid, ErrorKind.Validation, false, "The request is not well formed."),
        new(AgentErrorCodes.RequestTooLarge, ErrorKind.LimitExceeded, false, "The request's body is larger than the server allows."),
        new(AgentErrorCodes.RequestStreamLimit, ErrorKind.RateLimited, true, "The caller holds as many open event streams as the server allows."),
        new(AgentErrorCodes.FileNotFound, ErrorKind.NotFound, false, "The run has no such file."),
        new(AgentErrorCodes.HostNotSupported, ErrorKind.Unprocessable, false, "The run host does not support the operation."),
    ];

    private static readonly FrozenDictionary<string, AgentErrorDescriptor> ByCode = Entries.ToFrozenDictionary(e => e.Code, StringComparer.Ordinal);

    /// <summary>Every code, in the order of design 01, section 8.</summary>
    public static IReadOnlyList<AgentErrorDescriptor> All => Entries;

    /// <summary>Finds the description of a code.</summary>
    /// <param name="code">The code.</param>
    /// <param name="descriptor">The description, when the code is in the catalogue.</param>
    /// <returns>Whether the code is in the catalogue.</returns>
    public static bool TryGet(string code, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out AgentErrorDescriptor? descriptor) =>
        ByCode.TryGetValue(code ?? string.Empty, out descriptor);

    /// <summary>The description of a code.</summary>
    /// <param name="code">A code of <see cref="AgentErrorCodes"/>.</param>
    /// <returns>Its description.</returns>
    /// <exception cref="ArgumentException">The code is not in the catalogue.</exception>
    public static AgentErrorDescriptor Get(string code) =>
        TryGet(code, out var descriptor) ? descriptor : throw new ArgumentException($"'{code}' is not a code of the error catalogue.", nameof(code));

    /// <summary>Creates an error of a catalogued code, with its kind and retry flag.</summary>
    /// <param name="code">A code of <see cref="AgentErrorCodes"/>.</param>
    /// <param name="message">The message; the code's default message when null.</param>
    /// <param name="retryAfter">How long to wait before a retry, where known.</param>
    /// <param name="metadata">Further facts about the failure.</param>
    /// <returns>The error.</returns>
    /// <exception cref="ArgumentException">The code is not in the catalogue.</exception>
    public static AgentError Create(string code, string? message = null, TimeSpan? retryAfter = null, IReadOnlyDictionary<string, object?>? metadata = null)
    {
        var descriptor = Get(code);
        return new AgentError(descriptor.Code, descriptor.Kind, string.IsNullOrWhiteSpace(message) ? descriptor.DefaultMessage : message, descriptor.Retryable, retryAfter, metadata);
    }
}
