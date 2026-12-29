using System.Text.Json;
using System.Text.Json.Serialization;
using Prism.Studio.Canvas;

namespace Prism.Studio.Plans;

/// <summary>What the agent compiler writes and the runtime pack's builder reads (L01, section 5.1): everything Prism-Agents needs to build a
/// governed agent, with every reference already resolved and pinned. Schema <c>prism.studio/agent/1</c>.</summary>
public sealed record AgentPlan
{
    /// <summary>The schema of this plan.</summary>
    public const string Schema = "prism.studio/agent/1";

    /// <summary>The plan's schema.</summary>
    public string Plan { get; init; } = Schema;

    /// <summary>The agent's name: <c>&lt;solution&gt;--&lt;design&gt;</c>, or a pinned or inline name (L04, section 2).</summary>
    public required string Name { get; init; }

    /// <summary>What the agent does, as a delegating agent and a person see it.</summary>
    public string? Description { get; init; }

    /// <summary>The instructions, a template rendered for each run.</summary>
    public required string Instructions { get; init; }

    /// <summary>The model.</summary>
    public required ModelPlan Model { get; init; }

    /// <summary>The agent's limits.</summary>
    public LimitSettings Limits { get; init; } = new();

    /// <summary>The tools, ordered by reference.</summary>
    public IReadOnlyList<ToolPlan> Tools { get; init; } = [];

    /// <summary>The MCP servers, ordered by server.</summary>
    public IReadOnlyList<McpPlan> Mcp { get; init; } = [];

    /// <summary>Knowledge and memory of context layers.</summary>
    public IReadOnlyList<ContextBindingPlan> Context { get; init; } = [];

    /// <summary>The skills, ordered by name.</summary>
    public IReadOnlyList<SkillPlan> Skills { get; init; } = [];

    /// <summary>The guardrails, ordered by identifier, then stage.</summary>
    public IReadOnlyList<GuardrailPlan> Guardrails { get; init; } = [];

    /// <summary>The sandbox, when the agent has one.</summary>
    public SandboxPlan? Sandbox { get; init; }

    /// <summary>The answer's form.</summary>
    public OutputPlan Output { get; init; } = OutputPlan.Text;

    /// <summary>The agents this one delegates to, by pinned name.</summary>
    public IReadOnlyList<DelegatePlan> Delegates { get; init; } = [];

    /// <summary>The agents this one hands the conversation to, by pinned name.</summary>
    public IReadOnlyList<HandoffPlan> Handoffs { get; init; } = [];

    /// <summary>What history travels on a handoff: a member of <c>Prism.Agents.HandoffHistory</c> by name.</summary>
    public string HandoffHistory { get; init; } = "DropHandoffCalls";

    /// <summary>How a long conversation is compacted.</summary>
    public CompactionPlan? Compaction { get; init; }

    /// <summary>When the answer reaches the user: <c>Streaming</c>, or <c>AfterGuardrails</c> when an output guardrail may change it.</summary>
    public string OutputRelease { get; init; } = "Streaming";

    /// <summary>Properties this version of the plan does not know, kept so that a plan reads and writes back unchanged.</summary>
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? Extensions { get; init; }
}

/// <summary>The model: a route, a default of a kind, or a model of a connection.</summary>
/// <param name="Target"><c>route:&lt;name&gt;</c>, <c>default:&lt;kind&gt;</c>, or <c>&lt;connection&gt;/&lt;model&gt;</c>.</param>
public sealed record ModelPlan(string Target)
{
    /// <summary>The models to fall back to, each <c>&lt;connection&gt;/&lt;model&gt;</c>.</summary>
    public IReadOnlyList<string> Fallbacks { get; init; } = [];

    /// <summary>The sampling parameters.</summary>
    public ModelParametersPlan Parameters { get; init; } = new();
}

/// <summary>Sampling parameters; null is the model's default.</summary>
public sealed record ModelParametersPlan
{
    /// <summary>Temperature.</summary>
    public double? Temperature { get; init; }

    /// <summary>Nucleus sampling.</summary>
    public double? TopP { get; init; }

    /// <summary>Presence penalty.</summary>
    public double? PresencePenalty { get; init; }

    /// <summary>Frequency penalty.</summary>
    public double? FrequencyPenalty { get; init; }

    /// <summary>The most output tokens of one call.</summary>
    public int? MaxOutputTokens { get; init; }

    /// <summary>The reasoning effort, for a model that has one.</summary>
    public string? ReasoningEffort { get; init; }
}

/// <summary>A tool of the catalogue, as published: its descriptor is the plan's, whatever its source (L05, section 7).</summary>
/// <param name="Ref">The catalogue item's slug.</param>
/// <param name="Hash">The registration's hash.</param>
public sealed record ToolPlan(string Ref, string Hash)
{
    /// <summary>Where the tool's behaviour comes from.</summary>
    public required ToolSourcePlan Source { get; init; }

    /// <summary>What the model sees, and how the tool is governed.</summary>
    public required ToolDescriptorPlan Descriptor { get; init; }

    /// <summary>The name of the credential the tool reads at call time.</summary>
    public string? Credential { get; init; }

    /// <summary>Whether every call waits for a person, beyond what the workspace's policy says.</summary>
    public ToolApproval Approval { get; init; } = ToolApproval.Policy;
}

/// <summary>When a tool call waits for a person.</summary>
public enum ToolApproval
{
    /// <summary>As the workspace's policy says for the tool's risk.</summary>
    Policy,

    /// <summary>Always.</summary>
    Always,
}

/// <summary>A tool's source: <c>builtin</c>, <c>http</c>, <c>openapi</c>, <c>context</c>, or an extension's kind, with its settings.</summary>
public sealed record ToolSourcePlan(string Kind)
{
    /// <summary>The source's settings, by its own schema.</summary>
    public JsonElement Settings { get; init; } = PlanJson.EmptyObject;
}

/// <summary>A tool's descriptor as data: mirrors <c>Prism.Agents.Tools.ToolDescriptor</c>.</summary>
public sealed record ToolDescriptorPlan
{
    /// <summary>The name the model calls.</summary>
    public required string Name { get; init; }

    /// <summary>What the model reads to decide.</summary>
    public required string Description { get; init; }

    /// <summary>The JSON Schema of the arguments.</summary>
    public required JsonElement ParameterSchema { get; init; }

    /// <summary><c>ReadOnly</c>, <c>StateChanging</c> or <c>Destructive</c>.</summary>
    public required string Risk { get; init; }

    /// <summary>The time limit of one call.</summary>
    public int TimeoutSeconds { get; init; } = 60;

    /// <summary>The largest result the model is given.</summary>
    public int MaxResultBytes { get; init; } = 65536;

    /// <summary>What happens to a larger result.</summary>
    public string OnOverflow { get; init; } = "Truncate";

    /// <summary>Whether an error of the tool ends the run.</summary>
    public bool ErrorsEndRun { get; init; }

    /// <summary>Whether calls may run in parallel.</summary>
    public bool? ParallelSafe { get; init; }

    /// <summary>Whether the tool runs only in a sandbox.</summary>
    public bool RequiresSandbox { get; init; }

    /// <summary>The kinds of credential the tool accepts.</summary>
    public IReadOnlyList<string> CredentialKinds { get; init; } = [];
}

/// <summary>An MCP server registered for the workspace, with the tools of its accepted list.</summary>
public sealed record McpPlan(string Server, string PinnedToolsHash)
{
    /// <summary>The tools offered; all the accepted ones when empty.</summary>
    public IReadOnlyList<string> Tools { get; init; } = [];
}

/// <summary>Knowledge or memory of a context layer.</summary>
/// <param name="Kind"><c>knowledge</c> or <c>memory</c>.</param>
/// <param name="Binding">The context binding.</param>
public sealed record ContextBindingPlan(string Kind, string Binding)
{
    /// <summary>The retrieval template, <c>name@version</c>.</summary>
    public string? Retrieval { get; init; }

    /// <summary>The datasets.</summary>
    public IReadOnlyList<string> Datasets { get; init; } = [];

    /// <summary><c>provider</c>, <c>tools</c> or <c>both</c>.</summary>
    public string Mode { get; init; } = "provider";

    /// <summary>What the run does when the context layer cannot be reached: <c>fail</c> ends it, <c>continue</c> answers without the passages, <c>say</c>
    /// answers that the documents could not be consulted (T10.5).</summary>
    public string OnFailure { get; init; } = "continue";

    /// <summary>The memory's name, for memory.</summary>
    public string? Memory { get; init; }

    /// <summary><c>read</c>, <c>write</c> or <c>read-write</c>.</summary>
    public string Access { get; init; } = "read";
}

/// <summary>A skill at a version, which is its content hash (<see cref="SkillFormat"/>).</summary>
public sealed record SkillPlan(string Name, string Version)
{
    /// <summary>What the skill does and when to use it, from its front matter: what the model is told of it before it loads the skill (T8.4).</summary>
    public string? Description { get; init; }
}

/// <summary>A guardrail of the pack, with its settings.</summary>
/// <param name="Id">The guardrail, such as <c>pii.mask</c>.</param>
/// <param name="Hash">The registration's hash.</param>
/// <param name="Stage"><c>input</c>, <c>toolCall</c> or <c>output</c>.</param>
public sealed record GuardrailPlan(string Id, string Hash, string Stage)
{
    /// <summary>The settings, by the guardrail's schema.</summary>
    public JsonElement Settings { get; init; } = PlanJson.EmptyObject;

    /// <summary><c>block</c>, <c>change</c> or <c>escalate</c>.</summary>
    public string OnFinding { get; init; } = "block";

    /// <summary>Who an escalation goes to.</summary>
    public IReadOnlyList<string> EscalateTo { get; init; } = [];
}

/// <summary>A sandbox profile, as published.</summary>
public sealed record SandboxPlan(string Profile, string Hash)
{
    /// <summary>The isolation level, by name.</summary>
    public required string Isolation { get; init; }

    /// <summary>Whether the agent gets the code tool.</summary>
    public bool CodeExecution { get; init; }

    /// <summary>CPU, memory, time, output and files.</summary>
    public JsonElement Limits { get; init; } = PlanJson.EmptyObject;

    /// <summary>The destinations the sandbox may reach.</summary>
    public IReadOnlyList<string> AllowedDestinations { get; init; } = [];
}

/// <summary>The answer's form: <c>text</c>, or <c>schema</c> with a named JSON Schema.</summary>
public sealed record OutputPlan(string Mode)
{
    /// <summary>Free text.</summary>
    public static OutputPlan Text { get; } = new("text");

    /// <summary>The output's name.</summary>
    public string? Name { get; init; }

    /// <summary>The JSON Schema of a structured answer.</summary>
    public JsonElement? Schema { get; init; }

    /// <summary>How the schema is enforced.</summary>
    public string SchemaMode { get; init; } = "Native";
}

/// <summary>A delegate: another agent, by its pinned name (L05, section 3.3), with its risk computed at compile time (L04, section 3.1).</summary>
public sealed record DelegatePlan(string Agent, string Version, string Description, string Risk)
{
    /// <summary>Whether the conversation so far goes with the task.</summary>
    public bool PassConversation { get; init; }

    /// <summary>Whether the delegate's failure ends the parent's run.</summary>
    public bool FailureEndsRun { get; init; }

    /// <summary>The largest result the parent is given.</summary>
    public int MaxResultBytes { get; init; } = 65536;
}

/// <summary>A handoff target, by its pinned name.</summary>
public sealed record HandoffPlan(string Agent, string Version, string Description);

/// <summary>How a long conversation is compacted.</summary>
public sealed record CompactionPlan(string Strategy)
{
    /// <summary>The turns kept whole.</summary>
    public int KeepTurns { get; init; } = 12;

    /// <summary>The size to compact to.</summary>
    public int? TargetTokens { get; init; }
}
