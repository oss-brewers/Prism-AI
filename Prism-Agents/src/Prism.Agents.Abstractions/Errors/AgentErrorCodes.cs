namespace Prism.Agents;

/// <summary>The stable codes of <see cref="AgentError"/>, one constant for each code of design 01, section 8 (EXT-6). A code is never
/// removed or renamed within a major version; <see cref="AgentErrorCatalogue"/> describes each.</summary>
public static class AgentErrorCodes
{
    // General
    /// <summary><c>unexpected</c>: An unexpected error occurred. Its cause is in the log of the host.</summary>
    public const string Unexpected = "unexpected";
    /// <summary><c>configuration.invalid</c>: The configuration is not valid.</summary>
    public const string ConfigurationInvalid = "configuration.invalid";

    // Tenant
    /// <summary><c>tenant.unresolved</c>: The tenant of the call could not be resolved.</summary>
    public const string TenantUnresolved = "tenant.unresolved";
    /// <summary><c>tenant.suspended</c>: The tenant is suspended.</summary>
    public const string TenantSuspended = "tenant.suspended";
    /// <summary><c>tenant.unavailable</c>: The tenant's settings could not be read.</summary>
    public const string TenantUnavailable = "tenant.unavailable";
    /// <summary><c>tenant.not_found</c>: The tenant does not exist.</summary>
    public const string TenantNotFound = "tenant.not_found";
    /// <summary><c>tenant.deleting</c>: The tenant's deletion has started, or is not in a state that allows the operation.</summary>
    public const string TenantDeleting = "tenant.deleting";

    // Agent
    /// <summary><c>agent.unknown</c>: No agent of that name is registered.</summary>
    public const string AgentUnknown = "agent.unknown";
    /// <summary><c>agent.model_unknown</c>: The agent names a model that the gateway does not know.</summary>
    public const string AgentModelUnknown = "agent.model_unknown";
    /// <summary><c>agent.version_conflict</c>: A version of the agent with this number is registered with another configuration.</summary>
    public const string AgentVersionConflict = "agent.version_conflict";
    /// <summary><c>agent.version_unavailable</c>: The version of the agent that the run started with is not available.</summary>
    public const string AgentVersionUnavailable = "agent.version_unavailable";
    /// <summary><c>agent.target_unknown</c>: The agent names a handoff or delegation target that is not registered.</summary>
    public const string AgentTargetUnknown = "agent.target_unknown";

    // Model
    /// <summary><c>model.capability_missing</c>: The model lacks a capability that the agent needs.</summary>
    public const string ModelCapabilityMissing = "model.capability_missing";
    /// <summary><c>model.auth_failed</c>: The model provider refused the credential.</summary>
    public const string ModelAuthFailed = "model.auth_failed";
    /// <summary><c>model.rate_limited</c>: The model provider refused the call for load.</summary>
    public const string ModelRateLimited = "model.rate_limited";
    /// <summary><c>model.timeout</c>: The model did not answer in time.</summary>
    public const string ModelTimeout = "model.timeout";
    /// <summary><c>model.unavailable</c>: The model could not be reached.</summary>
    public const string ModelUnavailable = "model.unavailable";
    /// <summary><c>model.bad_request</c>: The model provider rejected the request.</summary>
    public const string ModelBadRequest = "model.bad_request";
    /// <summary><c>model.bad_response</c>: The model's response could not be used.</summary>
    public const string ModelBadResponse = "model.bad_response";
    /// <summary><c>model.unknown</c>: The model is unknown to the tenant: Prism Gateway's code, for a catalogue that changed after the run was admitted.</summary>
    public const string ModelUnknown = "model.unknown";
    /// <summary><c>connection.unknown</c>: The model's connection is unknown to the tenant.</summary>
    public const string ConnectionUnknown = "connection.unknown";
    /// <summary><c>route.unknown</c>: The model route is unknown to the tenant.</summary>
    public const string RouteUnknown = "route.unknown";
    /// <summary><c>model.not_permitted</c>: The tenant may no longer use the model or its connection.</summary>
    public const string ModelNotPermitted = "model.not_permitted";
    /// <summary><c>endpoint.blocked</c>: A model endpoint that the tenant supplied did not pass the outbound guard.</summary>
    public const string EndpointBlocked = "endpoint.blocked";
    /// <summary><c>gateway.unavailable</c>: Prism Gateway could not evaluate a check: the tenant's settings, a quota or its store.</summary>
    public const string GatewayUnavailable = "gateway.unavailable";

    // Tool
    /// <summary><c>tool.invalid</c>: A tool's definition is not valid.</summary>
    public const string ToolInvalid = "tool.invalid";
    /// <summary><c>tool.risk_missing</c>: A tool has no risk class.</summary>
    public const string ToolRiskMissing = "tool.risk_missing";
    /// <summary><c>tool.not_available</c>: The tool is not available to this agent or tenant.</summary>
    public const string ToolNotAvailable = "tool.not_available";
    /// <summary><c>tool.arguments_invalid</c>: The arguments of a tool call do not match the tool's schema.</summary>
    public const string ToolArgumentsInvalid = "tool.arguments_invalid";
    /// <summary><c>tool.failed</c>: A tool failed.</summary>
    public const string ToolFailed = "tool.failed";
    /// <summary><c>tool.approval_unavailable</c>: A tool needs approval, and no approval can be obtained.</summary>
    public const string ToolApprovalUnavailable = "tool.approval_unavailable";

    // Policy
    /// <summary><c>policy.not_permitted</c>: The tenant's policy does not permit this.</summary>
    public const string PolicyNotPermitted = "policy.not_permitted";
    /// <summary><c>policy.denied</c>: A policy denied this.</summary>
    public const string PolicyDenied = "policy.denied";
    /// <summary><c>policy.unavailable</c>: A policy could not be evaluated.</summary>
    public const string PolicyUnavailable = "policy.unavailable";
    /// <summary><c>settings.exceeds_deployment</c>: A tenant's settings would widen what the deployment allows.</summary>
    public const string SettingsExceedsDeployment = "settings.exceeds_deployment";
    /// <summary><c>settings.version_conflict</c>: The tenant's settings were changed since they were read.</summary>
    public const string SettingsVersionConflict = "settings.version_conflict";

    // Approval
    /// <summary><c>approval.rule_invalid</c>: An approval rule is not valid.</summary>
    public const string ApprovalRuleInvalid = "approval.rule_invalid";
    /// <summary><c>approval.expired</c>: The approval request expired.</summary>
    public const string ApprovalExpired = "approval.expired";
    /// <summary><c>approval.decision_refused</c>: The approver rules do not admit this decision.</summary>
    public const string ApprovalDecisionRefused = "approval.decision_refused";

    // Limits and quotas
    /// <summary><c>limits.invalid</c>: A limit is not positive and finite.</summary>
    public const string LimitsInvalid = "limits.invalid";
    /// <summary><c>limits.above_ceiling</c>: A limit is above its ceiling.</summary>
    public const string LimitsAboveCeiling = "limits.above_ceiling";
    /// <summary><c>limits.cost_unpriced</c>: A cost budget is set for a model that has no price.</summary>
    public const string LimitsCostUnpriced = "limits.cost_unpriced";
    /// <summary><c>quota.exceeded</c>: A quota of the tenant is reached for now.</summary>
    public const string QuotaExceeded = "quota.exceeded";
    /// <summary><c>quota.exhausted</c>: A quota of the tenant is used up for its period.</summary>
    public const string QuotaExhausted = "quota.exhausted";

    // Run
    /// <summary><c>run.idempotency_conflict</c>: The idempotency key was used for another request.</summary>
    public const string RunIdempotencyConflict = "run.idempotency_conflict";
    /// <summary><c>run.not_found</c>: The tenant has no such run; a run of another tenant is not found either (TEN-3).</summary>
    public const string RunNotFound = "run.not_found";
    /// <summary><c>run.not_waiting</c>: The run is not waiting for this answer.</summary>
    public const string RunNotWaiting = "run.not_waiting";
    /// <summary><c>run.already_answered</c>: The request has already been answered or decided (WP-4.7, WP-4.10).</summary>
    public const string RunAlreadyAnswered = "run.already_answered";
    /// <summary><c>run.not_suspended</c>: The run is not suspended.</summary>
    public const string RunNotSuspended = "run.not_suspended";
    /// <summary><c>run.already_ended</c>: The run has already ended.</summary>
    public const string RunAlreadyEnded = "run.already_ended";
    /// <summary><c>run.not_ended</c>: The run has not ended.</summary>
    public const string RunNotEnded = "run.not_ended";
    /// <summary><c>run.step_limit</c>: The run reached its step limit.</summary>
    public const string RunStepLimit = "run.step_limit";
    /// <summary><c>run.token_budget</c>: The run reached its token budget.</summary>
    public const string RunTokenBudget = "run.token_budget";
    /// <summary><c>run.cost_budget</c>: The run reached its cost budget.</summary>
    public const string RunCostBudget = "run.cost_budget";
    /// <summary><c>run.time_limit</c>: The run reached its time limit.</summary>
    public const string RunTimeLimit = "run.time_limit";
    /// <summary><c>run.loop_detected</c>: The run called the same tool with the same arguments too many times in a row.</summary>
    public const string RunLoopDetected = "run.loop_detected";
    /// <summary><c>run.cancelled</c>: The run was cancelled.</summary>
    public const string RunCancelled = "run.cancelled";
    /// <summary><c>run.depth_limit</c>: A child run would be deeper in its tree than the root's MaxDepth allows.</summary>
    public const string RunDepthLimit = "run.depth_limit";
    /// <summary><c>run.agent_limit</c>: A child run would bring its tree above the root's MaxAgents.</summary>
    public const string RunAgentLimit = "run.agent_limit";

    // Guardrails and hooks
    /// <summary><c>guardrail.blocked</c>: A guardrail blocked the content.</summary>
    public const string GuardrailBlocked = "guardrail.blocked";
    /// <summary><c>guardrail.unavailable</c>: A guardrail could not be evaluated.</summary>
    public const string GuardrailUnavailable = "guardrail.unavailable";
    /// <summary><c>hook.vetoed</c>: A hook vetoed the operation.</summary>
    public const string HookVetoed = "hook.vetoed";

    // Output and context
    /// <summary><c>output.invalid</c>: The output did not match its schema.</summary>
    public const string OutputInvalid = "output.invalid";
    /// <summary><c>context.window_exceeded</c>: The context does not fit the model's window.</summary>
    public const string ContextWindowExceeded = "context.window_exceeded";
    /// <summary><c>knowledge.unavailable</c>: The knowledge source could not be reached.</summary>
    public const string KnowledgeUnavailable = "knowledge.unavailable";
    /// <summary><c>context.strategy_rejected</c>: A context strategy returned a history that separates a tool call from its result or drops the
    /// latest user message; the built-in window strategy was applied in its place.</summary>
    public const string ContextStrategyRejected = "context.strategy_rejected";
    /// <summary><c>context.integrity_violated</c>: The history a request would carry separates a tool call from its result, or lacks the latest
    /// user message, and no strategy could repair it.</summary>
    public const string ContextIntegrityViolated = "context.integrity_violated";

    // Sessions
    /// <summary><c>session.busy</c>: Another run is advancing the session.</summary>
    public const string SessionBusy = "session.busy";
    /// <summary><c>session.expired</c>: The session has expired and cannot be continued.</summary>
    public const string SessionExpired = "session.expired";
    /// <summary><c>session.format_unsupported</c>: A message of the session was written in a format this release cannot read.</summary>
    public const string SessionFormatUnsupported = "session.format_unsupported";

    // Sandbox and files
    /// <summary><c>sandbox.unavailable</c>: The sandbox could not be reached.</summary>
    public const string SandboxUnavailable = "sandbox.unavailable";
    /// <summary><c>sandbox.isolation_too_low</c>: The sandbox's isolation level is below the minimum.</summary>
    public const string SandboxIsolationTooLow = "sandbox.isolation_too_low";
    /// <summary><c>sandbox.image_not_pinned</c>: The sandbox image is not pinned by digest.</summary>
    public const string SandboxImageNotPinned = "sandbox.image_not_pinned";
    /// <summary><c>sandbox.control_unavailable</c>: The sandbox provider lacks a control that the request needs.</summary>
    public const string SandboxControlUnavailable = "sandbox.control_unavailable";
    /// <summary><c>file.corrupt</c>: A stored file failed its checksum.</summary>
    public const string FileCorrupt = "file.corrupt";
    /// <summary><c>file.limit_exceeded</c>: A file is larger than a limit of Prism:Agents:Files allows.</summary>
    public const string FileLimitExceeded = "file.limit_exceeded";
    /// <summary><c>file.media_type_not_allowed</c>: The file's media type is not one that Prism:Agents:Files allows.</summary>
    public const string FileMediaTypeNotAllowed = "file.media_type_not_allowed";

    // Security
    /// <summary><c>auth.forbidden</c>: The caller lacks the permission for this operation.</summary>
    public const string AuthForbidden = "auth.forbidden";
    /// <summary><c>outbound.blocked</c>: The outbound guard blocked the address.</summary>
    public const string OutboundBlocked = "outbound.blocked";
    /// <summary><c>redaction.failed</c>: The redactor failed, and the content was not stored.</summary>
    public const string RedactionFailed = "redaction.failed";
    /// <summary><c>content.key_unavailable</c>: The key that encrypts or encrypted the content is not available.</summary>
    public const string ContentKeyUnavailable = "content.key_unavailable";
    /// <summary><c>content.corrupt</c>: Stored content failed its authentication or cannot be read.</summary>
    public const string ContentCorrupt = "content.corrupt";

    // Host and store
    /// <summary><c>host.start_refused</c>: The run host refused to start the run.</summary>
    public const string HostStartRefused = "host.start_refused";
    /// <summary><c>host.lost</c>: The run host lost the run.</summary>
    public const string HostLost = "host.lost";
    /// <summary><c>host.retries_exhausted</c>: The run host gave up after its retries.</summary>
    public const string HostRetriesExhausted = "host.retries_exhausted";
    /// <summary><c>host.erase_failed</c>: The run host did not erase what it holds of a run or a tenant.</summary>
    public const string HostEraseFailed = "host.erase_failed";
    /// <summary><c>checkpoint.unsupported</c>: The checkpoint was written by a format this release cannot read.</summary>
    public const string CheckpointUnsupported = "checkpoint.unsupported";
    /// <summary><c>checkpoint.corrupt</c>: The checkpoint is corrupt.</summary>
    public const string CheckpointCorrupt = "checkpoint.corrupt";
    /// <summary><c>store.unavailable</c>: The store could not be reached.</summary>
    public const string StoreUnavailable = "store.unavailable";

    // The server package (WP-8.4)
    /// <summary><c>request.invalid</c>: An HTTP request to the server package is not well formed: its body, a route value or a query value.</summary>
    public const string RequestInvalid = "request.invalid";
    /// <summary><c>request.too_large</c>: An HTTP request's body is larger than the server package's limit.</summary>
    public const string RequestTooLarge = "request.too_large";
    /// <summary><c>request.stream_limit</c>: The caller holds as many open event streams as the server package allows.</summary>
    public const string RequestStreamLimit = "request.stream_limit";
    /// <summary><c>file.not_found</c>: The run has no such file, or the file is gone.</summary>
    public const string FileNotFound = "file.not_found";
    /// <summary><c>host.not_supported</c>: The run host does not support the operation, such as a suspension or a queue of approvals.</summary>
    public const string HostNotSupported = "host.not_supported";
}
