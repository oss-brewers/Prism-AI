namespace Prism.Agents.Diagnostics;

/// <summary>The names of Prism-Agents' spans, attributes, events and metrics (design 11, sections 1 to 3; PLT-10). Those that the suite contract
/// fixes (the three suite attributes, the <c>prism.agents.</c> prefix of metrics, the generative-AI conventions of model and tool spans) are
/// compared with the contract by a test; a dashboard or an alert can match on any of them.</summary>
public static class PrismAgentsTelemetryNames
{
    /// <summary>The prefix of every metric of Prism-Agents' own.</summary>
    public const string MetricPrefix = "prism.agents.";

    /// <summary>The root of Prism-Agents' configuration keys.</summary>
    public const string ConfigurationRoot = "Prism:Agents:";

    /// <summary>The names of spans (design 11, section 2).</summary>
    public static class Spans
    {
        /// <summary>One segment of a run, from a claim to a rest.</summary>
        public const string Run = "prism.agents.run";

        /// <summary>One step (OBS-1).</summary>
        public const string Step = "prism.agents.step";

        /// <summary>One call of a context provider.</summary>
        public const string Context = "prism.agents.context";

        /// <summary>The step commit.</summary>
        public const string StepCommit = "prism.agents.step.commit";

        /// <summary>One execution in a sandbox.</summary>
        public const string SandboxExecute = "prism.agents.sandbox.execute";

        /// <summary>One retrieval from Prism-RAG.</summary>
        public const string Retrieval = "prism.agents.retrieval";

        /// <summary>The prefix of the framework's span of one call of the inner agent, followed by the agent's name.</summary>
        public const string InvokeAgent = "invoke_agent";

        /// <summary>The prefix of the function-invoking client's span of one tool call, followed by the tool's name.</summary>
        public const string ExecuteTool = "execute_tool";
    }

    /// <summary>The names of attributes, on spans, log scopes and metric dimensions.</summary>
    public static class Attributes
    {
        /// <summary>The tenant: on every span, log record and event (suite contract).</summary>
        public const string TenantId = "prism.tenant.id";

        /// <summary>The run: on every span, log record and event of a run (suite contract).</summary>
        public const string RunId = "prism.run.id";

        /// <summary>The session: on every span, log record and event of a run (suite contract).</summary>
        public const string SessionId = "prism.session.id";

        /// <summary>The agent's name.</summary>
        public const string AgentName = "prism.agent.name";

        /// <summary>The agent's version.</summary>
        public const string AgentVersion = "prism.agent.version";

        /// <summary>The root of the run's tree.</summary>
        public const string RootRunId = "prism.run.root_id";

        /// <summary>The step's index.</summary>
        public const string Step = "prism.step";

        /// <summary>The stable code of an error, of the error catalogue (<c>AgentErrorCodes</c>).</summary>
        public const string ErrorCode = "prism.error.code";

        /// <summary>The instance of the host that runs a segment.</summary>
        public const string HostInstance = "prism.host.instance";

        /// <summary>Whether a segment resumed a run that had rested.</summary>
        public const string Resumed = "prism.run.resumed";

        /// <summary>Why a segment rested: <c>wait</c>, <c>suspend</c>, <c>end</c>, <c>superseded</c> or <c>failed</c>.</summary>
        public const string Rest = "prism.run.rest";

        /// <summary>A run's status.</summary>
        public const string Status = "prism.run.status";

        /// <summary>Why a run ended.</summary>
        public const string EndReason = "prism.run.end_reason";

        /// <summary>Whether a step was replayed from its journal and reached no model.</summary>
        public const string Replayed = "prism.step.replayed";

        /// <summary>A context provider's key.</summary>
        public const string ContextProvider = "prism.context.provider";

        /// <summary>The number of items a context provider supplied.</summary>
        public const string ContextItems = "prism.context.items";

        /// <summary>The tokens of what a context provider supplied.</summary>
        public const string ContextTokens = "prism.context.tokens";

        /// <summary>The name of a tool (the generative-AI conventions).</summary>
        public const string ToolName = "gen_ai.tool.name";

        /// <summary>The id of a tool call (the generative-AI conventions).</summary>
        public const string ToolCallId = "gen_ai.tool.call.id";

        /// <summary>A tool's risk class.</summary>
        public const string ToolRisk = "prism.tool.risk";

        /// <summary>Screening's verdict on a tool call.</summary>
        public const string ToolVerdict = "prism.tool.verdict";

        /// <summary>The attempt of a tool call.</summary>
        public const string ToolAttempt = "prism.tool.attempt";

        /// <summary>The outcome of a tool call: <c>succeeded</c>, <c>failed</c>, <c>denied</c>, <c>rejected</c> or <c>skipped</c>.</summary>
        public const string ToolOutcome = "prism.tool.outcome";

        /// <summary>The kind of the store, such as <c>postgresql</c> or <c>in-memory</c>.</summary>
        public const string StoreKind = "prism.store.kind";

        /// <summary>The quota that refused.</summary>
        public const string Quota = "prism.quota";

        /// <summary>A sandbox provider.</summary>
        public const string SandboxProvider = "prism.sandbox.provider";

        /// <summary>The isolation level a sandbox was established at.</summary>
        public const string SandboxIsolation = "prism.sandbox.isolation";

        /// <summary>The outcome of a sandbox execution: <c>succeeded</c>, <c>failed</c> or <c>timed_out</c>.</summary>
        public const string SandboxOutcome = "prism.sandbox.outcome";

        /// <summary>The exit status of a sandbox execution.</summary>
        public const string SandboxExitCode = "prism.sandbox.exit_code";

        /// <summary>A guardrail's identifier.</summary>
        public const string Guardrail = "prism.guardrail.name";

        /// <summary>The stage of a guardrail.</summary>
        public const string GuardrailStage = "prism.guardrail.stage";

        /// <summary>A guardrail's verdict.</summary>
        public const string GuardrailVerdict = "prism.guardrail.verdict";

        /// <summary>The decision on an approval.</summary>
        public const string ApprovalDecision = "prism.approval.decision";

        /// <summary>The request id of an approval.</summary>
        public const string ApprovalRequest = "prism.approval.request_id";

        /// <summary>The arguments of a tool call, captured only when content capture is on, after redaction (the generative-AI conventions).</summary>
        public const string ToolCallArguments = "gen_ai.tool.call.arguments";

        /// <summary>The result of a tool call, captured only when content capture is on, after redaction (the generative-AI conventions).</summary>
        public const string ToolCallResult = "gen_ai.tool.call.result";

        /// <summary>The text of a step's response, captured only when content capture is on, after redaction.</summary>
        public const string StepOutput = "prism.content.output";

        /// <summary>What a context provider supplied, captured only when content capture is on, after redaction.</summary>
        public const string ContextContent = "prism.content.context";
    }

    /// <summary>The names of span events.</summary>
    public static class Events
    {
        /// <summary>On a context span: what a provider supplied was recorded as a context item, or read back from one.</summary>
        public const string ContextSupplied = "prism.agents.context.supplied";

        /// <summary>On a run span: the segment rests on an approval, one event per request.</summary>
        public const string ApprovalRequested = "prism.agents.approval.requested";
    }

    /// <summary>The names of Prism-Agents' instruments (design 11, section 3). Token and cost metrics are Prism Gateway's and are not duplicated
    /// here.</summary>
    public static class Metrics
    {
        /// <summary>Runs started, by agent.</summary>
        public const string RunStarted = "prism.agents.run.started";

        /// <summary>Runs ended, by agent, status and end reason.</summary>
        public const string RunEnded = "prism.agents.run.ended";

        /// <summary>The active time of runs that ended, in seconds, by agent and status.</summary>
        public const string RunActiveTime = "prism.agents.run.active_time";

        /// <summary>Segments of runs in flight in the process, by agent.</summary>
        public const string RunActive = "prism.agents.run.active";

        /// <summary>The duration of a step, in seconds, by agent.</summary>
        public const string StepDuration = "prism.agents.step.duration";

        /// <summary>A step's duration less its time in the model and in tools, in milliseconds, by store kind (NFR-PERF-1, NFR-PERF-4).</summary>
        public const string StepOverhead = "prism.agents.step.overhead";

        /// <summary>The time of the journal's step commit, in milliseconds, by store kind.</summary>
        public const string StepCommitDuration = "prism.agents.step.commit.duration";

        /// <summary>Tool calls, by agent, tool and outcome.</summary>
        public const string ToolCalls = "prism.agents.tool.calls";

        /// <summary>The duration of a tool call that ran, in seconds, by tool.</summary>
        public const string ToolDuration = "prism.agents.tool.duration";

        /// <summary>Approvals requested, by agent and tool.</summary>
        public const string ApprovalRequests = "prism.agents.approval.requests";

        /// <summary>The time from an approval's request to its decision, in seconds, by agent, tool and decision.</summary>
        public const string ApprovalWait = "prism.agents.approval.wait";

        /// <summary>Starts refused by a quota, by quota.</summary>
        public const string QuotaRefusals = "prism.agents.quota.refusals";

        /// <summary>Runs stopped by a limit of their budget, by agent and end reason.</summary>
        public const string BudgetStops = "prism.agents.budget.stops";

        /// <summary>Sandbox executions, by provider, isolation level and outcome.</summary>
        public const string SandboxExecutions = "prism.agents.sandbox.executions";

        /// <summary>The duration of a sandbox execution, in seconds, by provider.</summary>
        public const string SandboxDuration = "prism.agents.sandbox.duration";

        /// <summary>The duration of a context provider's call, in seconds, by provider.</summary>
        public const string ContextDuration = "prism.agents.context.duration";

        /// <summary>Guardrail verdicts other than an allow, by guardrail, stage and verdict.</summary>
        public const string GuardrailVerdicts = "prism.agents.guardrail.verdicts";
    }
}
