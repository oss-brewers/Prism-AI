using System.Text.Json;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Contracts;

/// <summary>The stable codes of the Agents module's errors.</summary>
public static class AgentsErrors
{
    /// <summary>No such tool credential in the workspace.</summary>
    public const string ToolCredentialNotFound = "tool_credential.not_found";

    /// <summary>A field of a tool credential is wrong; <c>errors</c> names it.</summary>
    public const string ToolCredentialInvalid = "tool_credential.invalid";

    /// <summary>Another tool credential of the workspace has the name.</summary>
    public const string ToolCredentialNameTaken = "tool_credential.name_taken";

    /// <summary>No installed plugin can test a tool credential of its kind.</summary>
    public const string ToolCredentialUntestable = "tool_credential.untestable";

    /// <summary>A tool needs a credential its settings do not name, or name one of another kind.</summary>
    public const string ToolCredentialMissing = "tool.credential_missing";

    /// <summary>A node names a tool no plugin provides.</summary>
    public const string ToolUnknown = "tool.unknown";

    /// <summary>No such MCP server in the workspace.</summary>
    public const string McpServerNotFound = "mcp_server.not_found";

    /// <summary>A field of an MCP server is wrong, its address private or its transport not allowed; <c>errors</c> names it.</summary>
    public const string McpServerInvalid = "mcp_server.invalid";

    /// <summary>Another MCP server of the workspace has the name.</summary>
    public const string McpServerNameTaken = "mcp_server.name_taken";

    /// <summary>No such schedule of the agent.</summary>
    public const string ScheduleNotFound = "agent_schedule.not_found";

    /// <summary>A field of a schedule is wrong, such as its cron expression or time zone; <c>errors</c> names it.</summary>
    public const string ScheduleInvalid = "agent_schedule.invalid";

    /// <summary>No such webhook of the agent.</summary>
    public const string WebhookNotFound = "webhook.not_found";

    /// <summary>The webhook's settings are not valid.</summary>
    public const string WebhookInvalid = "webhook.invalid";

    /// <summary>A call to a webhook did not pass its security; which check failed is not said.</summary>
    public const string WebhookUnauthorized = "webhook.unauthorized";

    /// <summary>A call to a webhook with a method it does not allow.</summary>
    public const string WebhookMethodNotAllowed = "webhook.method_not_allowed";

    /// <summary>A call to a webhook with a multipart body, which webhooks do not take.</summary>
    public const string WebhookMultipartUnsupported = "webhook.multipart_unsupported";

    /// <summary>A call to a webhook with a body over its limit.</summary>
    public const string WebhookPayloadTooLarge = "webhook.payload_too_large";

    /// <summary>A call to a webhook whose body is not JSON, or does not match the webhook's schema.</summary>
    public const string WebhookBodyInvalid = "webhook.body_invalid";

    /// <summary>The agent is not published for the public, so its public routes and embed tokens are closed.</summary>
    public const string NotPublic = "agent.not_public";

    /// <summary>No such agent in the workspace, or the caller cannot see it.</summary>
    public const string AgentNotFound = "agent.not_found";

    /// <summary>No such skill space in the workspace (FR-TOOL-030).</summary>
    public const string SkillSpaceNotFound = "skill_space.not_found";

    /// <summary>A field of a skill space is wrong, or its folder is not in the file manager; <c>errors</c> names it.</summary>
    public const string SkillSpaceInvalid = "skill_space.invalid";

    /// <summary>Another skill space of the workspace has the name.</summary>
    public const string SkillSpaceNameTaken = "skill_space.name_taken";

    /// <summary>No skill of that name in the skill space.</summary>
    public const string SkillNotFound = "skill.not_found";

    /// <summary>A field of an agent or of a request about one is wrong; <c>errors</c> names it.</summary>
    public const string AgentInvalid = "agent.invalid";

    /// <summary>A draft that is not a canvas of a version the platform reads.</summary>
    public const string DraftInvalid = "agent.draft_invalid";

    /// <summary>A publish of a draft whose checklist has errors.</summary>
    public const string ChecklistErrors = "agent.checklist_errors";

    /// <summary>No such version of the agent.</summary>
    public const string VersionNotFound = "agent.version_not_found";

    /// <summary>A delete of the version the agent publishes.</summary>
    public const string VersionPublished = "agent.version_published";

    /// <summary>No such template.</summary>
    public const string TemplateNotFound = "agent.template_not_found";

    /// <summary>An import of a document that is not an export of an agent.</summary>
    public const string ImportInvalid = "agent.import_invalid";

    /// <summary>A run of the published version of an agent that has none.</summary>
    public const string NotPublished = "agent.not_published";

    /// <summary>A run's input does not fit Begin's form; <c>errors</c> names the fields.</summary>
    public const string InputsInvalid = "agent.inputs_invalid";

    /// <summary>No such run of the agent, or the caller cannot see it.</summary>
    public const string RunNotFound = "agent.run_not_found";

    /// <summary>A reply to a request the run is not waiting for: answered already, or never asked.</summary>
    public const string RequestNotPending = "agent.request_not_pending";

    /// <summary>A reply that does not fit the request; <c>errors</c> says why.</summary>
    public const string ReplyInvalid = "agent.reply_invalid";

    /// <summary>A reply to, or the cancellation of, a run someone else started.</summary>
    public const string RunNotYours = "agent.run_not_yours";

    /// <summary>No such session of the agent, or it is someone else's.</summary>
    public const string SessionNotFound = "agent.session_not_found";

    /// <summary>No such attachment, or it is someone else's.</summary>
    public const string AttachmentNotFound = "agent.attachment_not_found";

    /// <summary>An attachment no parser reads.</summary>
    public const string AttachmentUnreadable = "agent.attachment_unreadable";

    /// <summary>A debug run of a node the draft does not have.</summary>
    public const string NodeNotFound = "agent.node_not_found";
}

/// <summary>The kinds of resource of the Agents module, by which a route asks for its permission.</summary>
public static class AgentsResources
{
    /// <summary>An agent, named by the route value <see cref="AgentRouteValue"/>.</summary>
    public const string Agent = "agent";

    /// <summary>The route value that names an agent.</summary>
    public const string AgentRouteValue = "agentId";
}

/// <summary>What an agent is, from its Begin node's mode (FR-AGT-010): <c>conversational</c>, <c>task</c> or <c>webhook</c>.</summary>
public static class AgentKinds
{
    /// <summary>A conversation.</summary>
    public const string Conversational = "conversational";

    /// <summary>A task run from a form.</summary>
    public const string Task = "task";

    /// <summary>A run from an HTTP request.</summary>
    public const string Webhook = "webhook";
}

/// <summary>An agent as the API shows it (FR-AGT-004…007).</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Kind">What it is, from its draft's Begin mode.</param>
/// <param name="SharingScope"><c>private</c> or <c>workspace</c>.</param>
/// <param name="OwnerUserId">Its owner.</param>
/// <param name="Tags">Its tags.</param>
/// <param name="PublishedVersion">The number of the version its runs use, or null before its first publish.</param>
/// <param name="DraftHash">The definition hash of its draft.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record AgentDto(
    AgentId Id,
    string Name,
    string? Description,
    string Kind,
    string SharingScope,
    UserId OwnerUserId,
    IReadOnlyList<string> Tags,
    int? PublishedVersion,
    string DraftHash,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>A request to create an agent: blank, or from a template (FR-AGT-002).</summary>
/// <param name="Name">Its name.</param>
public sealed record CreateAgentRequest(string Name)
{
    /// <summary>What it is for.</summary>
    public string? Description { get; init; }

    /// <summary>The slug of the template it starts from; a blank conversational canvas when none.</summary>
    public string? Template { get; init; }

    /// <summary><c>private</c> (the default) or <c>workspace</c>.</summary>
    public string? SharingScope { get; init; }

    /// <summary>Its tags.</summary>
    public IReadOnlyList<string>? Tags { get; init; }
}

/// <summary>A change of an agent's name, description or sharing scope; what is null stays as it is.</summary>
public sealed record UpdateAgentRequest
{
    /// <summary>A new name.</summary>
    public string? Name { get; init; }

    /// <summary>A new description; empty text removes it.</summary>
    public string? Description { get; init; }

    /// <summary><c>private</c> or <c>workspace</c>; only the owner, or the workspace's owners and admins, may change it.</summary>
    public string? SharingScope { get; init; }
}

/// <summary>An agent's draft: its canvas and its definition hash.</summary>
/// <param name="Canvas">The canvas document (design document 04, section 4).</param>
/// <param name="Hash">Its definition hash.</param>
/// <param name="Checklist">What the validator finds in it.</param>
public sealed record AgentDraftDto(JsonElement Canvas, string Hash, ChecklistDto Checklist);

/// <summary>A draft to save; the agent's draft is replaced by it (FR-AGT-004).</summary>
/// <param name="Canvas">The canvas document.</param>
public sealed record SaveDraftRequest(JsonElement Canvas);

/// <summary>One finding of the checklist.</summary>
/// <param name="NodeId">The node it is about, or null for the canvas.</param>
/// <param name="Severity"><c>error</c> or <c>warning</c>.</param>
/// <param name="Code">A stable code, such as <c>canvas.begin_missing</c>.</param>
/// <param name="Message">What is wrong.</param>
public sealed record ChecklistItemDto(string? NodeId, string Severity, string Code, string Message);

/// <summary>The checklist of a canvas (design document 04, section 4): its issues; a canvas with errors cannot be published.</summary>
/// <param name="Items">The issues.</param>
/// <param name="HasErrors">Whether one of them is an error.</param>
public sealed record ChecklistDto(IReadOnlyList<ChecklistItemDto> Items, bool HasErrors);

/// <summary>A publish of the draft as the next version.</summary>
public sealed record PublishAgentRequest
{
    /// <summary>What changed, for the versions list.</summary>
    public string? Notes { get; init; }
}

/// <summary>A published version of an agent (FR-AGT-004). It never changes, but for its name.</summary>
/// <param name="Number">Its number, from 1.</param>
/// <param name="Name">The name a person gave it, if any.</param>
/// <param name="Notes">What changed.</param>
/// <param name="DefinitionHash">The definition hash of its canvas.</param>
/// <param name="PublishedAt">When it was published.</param>
/// <param name="PublishedBy">Who published it.</param>
/// <param name="IsPublished">Whether it is the version the agent's runs use.</param>
public sealed record AgentVersionDto(int Number, string? Name, string? Notes, string DefinitionHash, DateTimeOffset PublishedAt, UserId PublishedBy, bool IsPublished)
{
    /// <summary>Its canvas, when one version is asked for.</summary>
    public JsonElement? Canvas { get; init; }
}

/// <summary>A new name for a version.</summary>
/// <param name="Name">The name; empty text removes it.</param>
public sealed record RenameVersionRequest(string? Name);

/// <summary>The tags of an agent, replacing those it has.</summary>
/// <param name="Tags">The tags.</param>
public sealed record SetTagsRequest(IReadOnlyList<string> Tags);

/// <summary>What an export names that another workspace must provide: models, datasets, tools and credentials, by name.</summary>
/// <param name="Models">The models, <c>model@instance@provider</c>.</param>
/// <param name="Datasets">The datasets, by name.</param>
/// <param name="Tools">The tools, by name.</param>
/// <param name="Credentials">The credentials the environment variables stand for, by name.</param>
public sealed record AgentExportResources(IReadOnlyList<string> Models, IReadOnlyList<string> Datasets, IReadOnlyList<string> Tools, IReadOnlyList<string> Credentials);

/// <summary>
/// An agent as a versioned JSON document another workspace can import (FR-AGT-006): its name, description, tags and the
/// canvas of its draft, with its resources by name; never a secret, only the names of the credentials it needs.
/// </summary>
/// <param name="Format">Always <see cref="CurrentFormat"/>.</param>
/// <param name="Name">The agent's name.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Tags">Its tags.</param>
/// <param name="Canvas">The canvas, with every dataset named by its name in place of its id.</param>
/// <param name="Resources">What the canvas needs.</param>
public sealed record AgentExport(string Format, string Name, string? Description, IReadOnlyList<string> Tags, JsonElement Canvas, AgentExportResources Resources)
{
    /// <summary>The format this release writes and reads.</summary>
    public const string CurrentFormat = "prismrag.agent/1";
}

/// <summary>A resource an import could not map to one of the workspace's.</summary>
/// <param name="Kind"><c>model</c>, <c>dataset</c>, <c>tool</c> or <c>credential</c>.</param>
/// <param name="Name">Its name in the export.</param>
public sealed record MissingResource(string Kind, string Name);

/// <summary>What an import made: the agent, and what it could not map, which its checklist names too.</summary>
/// <param name="Agent">The agent.</param>
/// <param name="Missing">The resources the workspace does not have.</param>
public sealed record ImportAgentResponse(AgentDto Agent, IReadOnlyList<MissingResource> Missing);

/// <summary>A template an agent can start from (FR-AGT-002).</summary>
/// <param name="Slug">Its id.</param>
/// <param name="Title">Its title.</param>
/// <param name="Description">What it does.</param>
/// <param name="Category">Its category, such as <c>support</c>.</param>
/// <param name="Locale">Its language.</param>
/// <param name="Kind">What an agent made from it is.</param>
public sealed record AgentTemplateDto(string Slug, string Title, string? Description, string Category, string Locale, string Kind);

/// <summary>A connection point of a node type.</summary>
/// <param name="Name">Its name.</param>
/// <param name="DataType">What flows through it.</param>
public sealed record NodePortDto(string Name, string DataType)
{
    /// <summary>For an input, whether several edges may enter it; an input that does not takes one edge.</summary>
    public bool AllowsMultiple { get; init; }
}

/// <summary>A named value a node type writes, or a variable a container gives its body.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Type">Its type.</param>
/// <param name="Description">What it holds.</param>
public sealed record NodeValueDto(string Name, string Type, string? Description);

/// <summary>A node type of the catalogue, from which the canvas draws and configures a node (design document 04, section 4).</summary>
/// <param name="TypeId">Its id.</param>
/// <param name="DisplayName">Its name.</param>
/// <param name="Category"><c>agent</c>, <c>ingestion</c> or <c>shared</c>.</param>
/// <param name="Description">What it does.</param>
/// <param name="ConfigSchema">The JSON Schema of its configuration.</param>
/// <param name="Outputs">Its output ports.</param>
/// <param name="OutputValues">The values it writes.</param>
/// <param name="BodyScope">For a container, the scope of its body's variables.</param>
/// <param name="BodyValues">For a container, its body's variables.</param>
/// <param name="RequestPorts">The kinds of request it may suspend a run with.</param>
/// <param name="Repeatable">Whether its effect may be repeated after a recovery.</param>
/// <param name="UiHints">Hints for the canvas.</param>
public sealed record NodeCatalogItem(
    string TypeId,
    string DisplayName,
    string Category,
    string? Description,
    JsonElement ConfigSchema,
    IReadOnlyList<NodePortDto> Outputs,
    IReadOnlyList<NodeValueDto> OutputValues,
    string? BodyScope,
    IReadOnlyList<NodeValueDto> BodyValues,
    IReadOnlyList<string> RequestPorts,
    bool Repeatable,
    IReadOnlyDictionary<string, string> UiHints)
{
    /// <summary>
    /// Its input ports, when it declares them; a node type that declares none takes any number of edges into its one
    /// input, as most do.
    /// </summary>
    public IReadOnlyList<NodePortDto> Inputs { get; init; } = [];

    /// <summary>
    /// The property of its configuration whose items' names are further output ports, such as the cases of a Switch;
    /// null when its ports are only <see cref="Outputs"/>.
    /// </summary>
    public string? ConfiguredOutputs { get; init; }

    /// <summary>
    /// The property of its configuration that declares further output values as <c>{ name, type }</c> items, such as a
    /// Code node's outputs; null when there are none.
    /// </summary>
    public string? ConfiguredValues { get; init; }
}

/// <summary>A tool of the catalogue an agent node can be given (FR-TOOL-001).</summary>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it does.</param>
/// <param name="ParameterSchema">The JSON Schema of its arguments.</param>
/// <param name="SettingsSchema">The JSON Schema of its settings.</param>
/// <param name="CredentialKinds">The kinds of credential it needs.</param>
/// <param name="HasSideEffects">Whether it changes something outside the run.</param>
/// <param name="RequiresApprovalByDefault">Whether a call waits for a person's approval unless the node says otherwise.</param>
public sealed record ToolCatalogItem(string Name, string Description, JsonElement ParameterSchema, JsonElement SettingsSchema, IReadOnlyList<string> CredentialKinds, bool HasSideEffects, bool RequiresApprovalByDefault);

/// <summary>A run of an agent to start (FR-AGT-040): a message or a task's form, in a session, of the published version or, to test, the draft.</summary>
public sealed record StartRunRequest
{
    /// <summary>The user's message, for a conversational agent.</summary>
    public string? Query { get; init; }

    /// <summary>The values of Begin's form, by field name.</summary>
    public JsonElement? Inputs { get; init; }

    /// <summary>The session to continue; a new one when none.</summary>
    public Guid? Session { get; init; }

    /// <summary><c>published</c> (the default) or <c>test</c>, which runs the draft and needs the right to edit the agent.</summary>
    public string? Mode { get; init; }

    /// <summary>The attachments the run is given as <c>sys.files</c>.</summary>
    public IReadOnlyList<Guid>? Files { get; init; }

    /// <summary>Whether the events are streamed (the default) or the run is answered once it rests.</summary>
    public bool Stream { get; init; } = true;
}

/// <summary>A run of an agent (FR-AGT-040…042).</summary>
/// <param name="Id">The run.</param>
/// <param name="Status"><c>queued</c>, <c>running</c>, <c>suspended</c>, <c>succeeded</c>, <c>failed</c>, <c>cancelled</c> or <c>expired</c>.</param>
/// <param name="Session">The session it belongs to.</param>
/// <param name="Mode"><c>published</c> or <c>test</c>.</param>
/// <param name="VersionHash">The definition hash of the canvas it runs.</param>
/// <param name="CreatedAt">When it was started.</param>
/// <param name="FinishedAt">When it ended.</param>
/// <param name="Steps">The node activations it took.</param>
public sealed record RunDto(RunId Id, string Status, Guid? Session, string Mode, string VersionHash, DateTimeOffset CreatedAt, DateTimeOffset? FinishedAt, int Steps)
{
    /// <summary>Its outputs, once it succeeded.</summary>
    public JsonElement? Outputs { get; init; }

    /// <summary>Why it failed, as problem details.</summary>
    public JsonElement? Error { get; init; }

    /// <summary>The model tokens it used.</summary>
    public JsonElement? Usage { get; init; }

    /// <summary>The text of its answer, for a run that rested.</summary>
    public string? Content { get; init; }
}

/// <summary>An event of a run, as a stream carries it (document 05 of the product specification, section 4.2).</summary>
/// <param name="Run">The run.</param>
/// <param name="Sequence">Its position in the run's stream, which <c>Last-Event-ID</c> resumes after.</param>
/// <param name="At">When it happened.</param>
/// <param name="Type">Its type, such as <c>node.completed</c>.</param>
/// <param name="NodeId">The node it concerns.</param>
/// <param name="Data">What it carries.</param>
public sealed record RunEventDto(RunId Run, long Sequence, DateTimeOffset At, string Type, string? NodeId, JsonElement Data);

/// <summary>An answer to a run's request for input (FR-AGT-049).</summary>
/// <param name="RequestId">The request, from <c>input.requested</c>.</param>
/// <param name="Payload">The answer: text, or the values of the form asked for.</param>
public sealed record RespondToRunRequest(string RequestId, JsonElement Payload);

/// <summary>An answer to a run's request for approval (FR-AGT-050).</summary>
/// <param name="RequestId">The request, from <c>approval.requested</c>.</param>
/// <param name="Approved">Whether it is approved.</param>
public sealed record ApproveRunRequest(string RequestId, bool Approved)
{
    /// <summary>Why, for the run's record.</summary>
    public string? Reason { get; init; }
}

/// <summary>A node of the draft run alone (FR-AGT-042), with the values its references read.</summary>
public sealed record DebugNodeRequest
{
    /// <summary>The outputs of the nodes it reads, by node id.</summary>
    public JsonElement? Nodes { get; init; }

    /// <summary>The system variables it reads, such as <c>query</c>.</summary>
    public JsonElement? Sys { get; init; }

    /// <summary>The conversation variables it reads.</summary>
    public JsonElement? Conv { get; init; }
}

/// <summary>What a node run alone did.</summary>
/// <param name="Run">The run it was.</param>
/// <param name="Status">How the run rested.</param>
/// <param name="Outputs">The node's outputs.</param>
/// <param name="Events">The run's events.</param>
public sealed record DebugNodeResponse(RunId Run, string Status, JsonElement? Outputs, IReadOnlyList<RunEventDto> Events);

/// <summary>One node activation of a run's trace (FR-AGT-041).</summary>
/// <param name="NodeId">The node.</param>
/// <param name="Step">The run's step it was.</param>
/// <param name="Status"><c>running</c>, <c>waiting</c>, <c>completed</c> or <c>failed</c>.</param>
/// <param name="StartedAt">When it began.</param>
/// <param name="FinishedAt">When it ended.</param>
/// <param name="DurationMs">How long it ran.</param>
/// <param name="Port">The port it continued on.</param>
/// <param name="Inputs">A summary of its resolved inputs.</param>
/// <param name="Outputs">A summary of its outputs.</param>
/// <param name="Usage">Its model tokens.</param>
/// <param name="Error">Its failure.</param>
public sealed record TraceEntryDto(string NodeId, int Step, string Status, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, double? DurationMs, string? Port, string? Inputs, string? Outputs, JsonElement? Usage, JsonElement? Error);

/// <summary>A run's trace: its node activations in the order they started.</summary>
/// <param name="Run">The run.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Nodes">The activations.</param>
public sealed record RunTraceDto(RunId Run, string Status, IReadOnlyList<TraceEntryDto> Nodes);

/// <summary>A session of an agent (FR-AGT-046): a user's conversation with it, and the variables its runs keep.</summary>
/// <param name="Id">The session.</param>
/// <param name="Title">Its title.</param>
/// <param name="Variables">Its conversation variables.</param>
/// <param name="Turns">The runs it had.</param>
/// <param name="CreatedAt">When it began.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record SessionDto(Guid Id, string Title, JsonElement Variables, int Turns, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>A message of a session.</summary>
/// <param name="Seq">Its place in the session.</param>
/// <param name="Role"><c>user</c> or <c>assistant</c>.</param>
/// <param name="Content">What was said.</param>
/// <param name="Run">The run it belongs to.</param>
/// <param name="Attachments">The attachments it carried.</param>
/// <param name="CreatedAt">When it was said.</param>
public sealed record SessionMessageDto(int Seq, string Role, string Content, RunId? Run, IReadOnlyList<Guid> Attachments, DateTimeOffset CreatedAt);

/// <summary>A session with its messages.</summary>
/// <param name="Session">The session.</param>
/// <param name="Messages">Its messages, oldest first.</param>
public sealed record SessionDetailDto(SessionDto Session, IReadOnlyList<SessionMessageDto> Messages);

/// <summary>A session to begin.</summary>
public sealed record CreateSessionRequest
{
    /// <summary>Its title.</summary>
    public string? Title { get; init; }
}

/// <summary>A new title of a session.</summary>
/// <param name="Title">The title.</param>
public sealed record RenameSessionRequest(string Title);

/// <summary>A file given to an agent's runs (FR-AGT-054): kept with its session, never added to a dataset.</summary>
/// <param name="Id">The attachment.</param>
/// <param name="Name">The file's name.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="SizeBytes">Its length.</param>
/// <param name="Session">The session it is kept with; none until a run takes it.</param>
/// <param name="CreatedAt">When it was uploaded.</param>
/// <param name="ExpiresAt">When it is removed, unless a session keeps it.</param>
public sealed record AttachmentDto(Guid Id, string Name, string MediaType, long SizeBytes, Guid? Session, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt);

/// <summary>The text of an attachment, parsed on demand.</summary>
/// <param name="Id">The attachment.</param>
/// <param name="Parser">The parser that read it.</param>
/// <param name="Text">Its text.</param>
public sealed record AttachmentTextDto(Guid Id, string Parser, string Text);

/// <summary>A named credential of the workspace that tools use (FR-TOOL-002), such as a search API's key. Its value is never returned.</summary>
/// <param name="Id">The credential.</param>
/// <param name="Name">Its name, which a tool's settings give.</param>
/// <param name="Kind">The kind of credential, such as <c>api-key</c> or <c>smtp</c>.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record ToolCredentialDto(Guid Id, string Name, string Kind, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>A tool credential to create.</summary>
/// <param name="Name">Its name, unique in the workspace.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="Value">The secret, which is stored encrypted and never returned.</param>
public sealed record CreateToolCredentialRequest(string Name, string Kind, string Value);

/// <summary>A change of a tool credential: a new name, a new value, or both.</summary>
public sealed record UpdateToolCredentialRequest
{
    /// <summary>A new name.</summary>
    public string? Name { get; init; }

    /// <summary>A new value, which replaces the stored one.</summary>
    public string? Value { get; init; }
}

/// <summary>How the test of a tool credential went (FR-AGT-022): a database credential connects, for example.</summary>
/// <param name="Succeeded">True when the credential worked.</param>
/// <param name="Message">What happened; never the credential.</param>
/// <param name="DurationMs">How long the test took.</param>
public sealed record ToolCredentialTestDto(bool Succeeded, string Message, long DurationMs);

/// <summary>The settings of one tool of an MCP server.</summary>
/// <param name="TimeoutMs">How long a call may take; the operator's default when none is given.</param>
/// <param name="RequireApproval">Whether a call waits for a person's approval.</param>
/// <param name="Enabled">Whether agents may use the tool.</param>
public sealed record McpToolSettingsDto(int? TimeoutMs = null, bool RequireApproval = false, bool Enabled = true);

/// <summary>An MCP server of the workspace (FR-TOOL-010). Its headers' values are secrets and never returned.</summary>
/// <param name="Id">The server.</param>
/// <param name="Name">Its name, which agents' settings give.</param>
/// <param name="Transport"><c>http</c>, <c>sse</c> or <c>stdio</c>.</param>
/// <param name="Url">Its address, for HTTP.</param>
/// <param name="Command">Its command, for stdio.</param>
/// <param name="Arguments">The command's arguments.</param>
/// <param name="Headers">The names of the headers sent to it.</param>
/// <param name="Tools">Its tools' settings, by name.</param>
/// <param name="CreatedAt">When it was registered.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record McpServerDto(Guid Id, string Name, string Transport, Uri? Url, string? Command, IReadOnlyList<string> Arguments, IReadOnlyList<string> Headers, IReadOnlyDictionary<string, McpToolSettingsDto> Tools, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>An MCP server to register.</summary>
/// <param name="Name">Its name, unique in the workspace.</param>
/// <param name="Transport"><c>http</c>, <c>sse</c> or <c>stdio</c>.</param>
public sealed record CreateMcpServerRequest(string Name, string Transport)
{
    /// <summary>Its address, for HTTP.</summary>
    public Uri? Url { get; init; }

    /// <summary>Its command, for stdio.</summary>
    public string? Command { get; init; }

    /// <summary>The command's arguments.</summary>
    public IReadOnlyList<string>? Arguments { get; init; }

    /// <summary>The headers to send, such as an <c>Authorization</c> header; their values are stored as secrets.</summary>
    public IReadOnlyDictionary<string, string>? Headers { get; init; }

    /// <summary>Its tools' settings, by name.</summary>
    public IReadOnlyDictionary<string, McpToolSettingsDto>? Tools { get; init; }
}

/// <summary>A change of an MCP server: what is given replaces what it had; the headers, when given, replace them all.</summary>
public sealed record UpdateMcpServerRequest
{
    /// <summary>A new name.</summary>
    public string? Name { get; init; }

    /// <summary>A new address.</summary>
    public Uri? Url { get; init; }

    /// <summary>A new command.</summary>
    public string? Command { get; init; }

    /// <summary>New arguments.</summary>
    public IReadOnlyList<string>? Arguments { get; init; }

    /// <summary>New headers.</summary>
    public IReadOnlyDictionary<string, string>? Headers { get; init; }

    /// <summary>New settings of its tools.</summary>
    public IReadOnlyDictionary<string, McpToolSettingsDto>? Tools { get; init; }
}

/// <summary>A tool an MCP server lists.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it does.</param>
/// <param name="Schema">The JSON Schema of its arguments.</param>
/// <param name="RequireApproval">Whether a call waits for approval, as the server's settings say.</param>
public sealed record McpToolDto(string Name, string Description, System.Text.Json.JsonElement Schema, bool RequireApproval);

/// <summary>What a test of an MCP server found: whether it answered, the tools it lists, or why it did not.</summary>
/// <param name="Succeeded">True when the server answered.</param>
/// <param name="Tools">Its tools.</param>
/// <param name="Error">Why it did not answer.</param>
public sealed record McpServerTestDto(bool Succeeded, IReadOnlyList<McpToolDto> Tools, string? Error = null);

/// <summary>A server list to import, in the common <c>{ "mcpServers": { name: { url | command, args, headers } } }</c> form.</summary>
/// <param name="Document">The document.</param>
public sealed record ImportMcpServersRequest(System.Text.Json.JsonElement Document);

/// <summary>What an import did: the servers it registered, and those it skipped, with why.</summary>
/// <param name="Created">The names registered.</param>
/// <param name="Skipped">The names skipped, with the reason.</param>
public sealed record McpImportResultDto(IReadOnlyList<string> Created, IReadOnlyDictionary<string, string> Skipped);

/// <summary>The security schemes of a webhook (FR-AGT-051).</summary>
public static class WebhookSecuritySchemes
{
    /// <summary>No check beyond the path's token.</summary>
    public const string None = "none";

    /// <summary>A header carries the secret.</summary>
    public const string Token = "token";

    /// <summary>HTTP basic authentication with the webhook's user name and the secret.</summary>
    public const string Basic = "basic";

    /// <summary>An HMAC-SHA256 of <c>{timestamp}.{body}</c> keyed by the secret, with the timestamp within the tolerance.</summary>
    public const string Hmac = "hmac";

    /// <summary>A bearer JWT signed with HS256 by the secret, with its expiry and, when set, its issuer and audience.</summary>
    public const string Jwt = "jwt";

    /// <summary>Every scheme.</summary>
    public static IReadOnlyList<string> All { get; } = [None, Token, Basic, Hmac, Jwt];
}

/// <summary>The response modes of a webhook.</summary>
public static class WebhookResponseModes
{
    /// <summary>Answer 202 with the run's id at once; the run goes on alone.</summary>
    public const string Accepted = "accepted";

    /// <summary>Wait for the run, up to the webhook's limit, and answer its outputs; 202 when it takes longer.</summary>
    public const string Final = "final";
}

/// <summary>A new webhook of an agent; the secret is made by the platform and shown once.</summary>
public sealed record CreateWebhookRequest
{
    /// <summary>The methods it takes; POST when none are given.</summary>
    public IReadOnlyList<string>? Methods { get; init; }

    /// <summary>Its security scheme (<see cref="WebhookSecuritySchemes"/>); <c>hmac</c> when none is given.</summary>
    public string? Security { get; init; }

    /// <summary>The header of the token scheme, or of the HMAC signature; <c>X-Webhook-Token</c> or <c>X-Signature</c> when none is given.</summary>
    public string? Header { get; init; }

    /// <summary>The user name of the basic scheme.</summary>
    public string? Username { get; init; }

    /// <summary>How far an HMAC timestamp may lie from the platform's clock, in seconds; 300 when none is given.</summary>
    public int? ToleranceSeconds { get; init; }

    /// <summary>The issuer a JWT must name, if any.</summary>
    public string? Issuer { get; init; }

    /// <summary>The audience a JWT must name, if any.</summary>
    public string? Audience { get; init; }

    /// <summary>The addresses and ranges (CIDR) calls may come from; any when none are given.</summary>
    public IReadOnlyList<string>? IpAllowList { get; init; }

    /// <summary>A JSON Schema the body must meet: its required properties and their types.</summary>
    public JsonElement? Schema { get; init; }

    /// <summary>Its response mode (<see cref="WebhookResponseModes"/>); <c>accepted</c> when none is given.</summary>
    public string? ResponseMode { get; init; }

    /// <summary>The largest body it takes, in bytes; 1 MiB when none is given.</summary>
    public int? BodyLimitBytes { get; init; }

    /// <summary>How long the final mode waits for the run, in seconds; 30 when none is given.</summary>
    public int? FinalTimeoutSeconds { get; init; }
}

/// <summary>A change of a webhook's settings; what is not given stays.</summary>
public sealed record UpdateWebhookRequest
{
    /// <summary>The methods it takes.</summary>
    public IReadOnlyList<string>? Methods { get; init; }

    /// <summary>The header of the token or HMAC scheme.</summary>
    public string? Header { get; init; }

    /// <summary>The user name of the basic scheme.</summary>
    public string? Username { get; init; }

    /// <summary>The HMAC timestamp tolerance, in seconds.</summary>
    public int? ToleranceSeconds { get; init; }

    /// <summary>The issuer a JWT must name.</summary>
    public string? Issuer { get; init; }

    /// <summary>The audience a JWT must name.</summary>
    public string? Audience { get; init; }

    /// <summary>The addresses and ranges calls may come from.</summary>
    public IReadOnlyList<string>? IpAllowList { get; init; }

    /// <summary>The schema the body must meet.</summary>
    public JsonElement? Schema { get; init; }

    /// <summary>The response mode.</summary>
    public string? ResponseMode { get; init; }

    /// <summary>The largest body, in bytes.</summary>
    public int? BodyLimitBytes { get; init; }

    /// <summary>How long the final mode waits, in seconds.</summary>
    public int? FinalTimeoutSeconds { get; init; }
}

/// <summary>A webhook of an agent; its secret is never shown again after it is made or rotated.</summary>
/// <param name="Id">The webhook's id.</param>
/// <param name="AgentId">The agent it starts.</param>
/// <param name="Path">The path that calls it, under the API's address.</param>
/// <param name="Methods">The methods it takes.</param>
/// <param name="Security">Its security scheme.</param>
/// <param name="Header">The header of the token or HMAC scheme.</param>
/// <param name="Username">The user name of the basic scheme.</param>
/// <param name="ToleranceSeconds">The HMAC timestamp tolerance.</param>
/// <param name="Issuer">The issuer a JWT must name.</param>
/// <param name="Audience">The audience a JWT must name.</param>
/// <param name="IpAllowList">The addresses calls may come from.</param>
/// <param name="Schema">The schema the body must meet.</param>
/// <param name="ResponseMode">Its response mode.</param>
/// <param name="BodyLimitBytes">The largest body.</param>
/// <param name="FinalTimeoutSeconds">How long the final mode waits.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="RotatedAt">When its secret was last made.</param>
public sealed record WebhookDto(Guid Id, AgentId AgentId, string Path, IReadOnlyList<string> Methods, string Security, string? Header, string? Username, int ToleranceSeconds, string? Issuer, string? Audience,
    IReadOnlyList<string> IpAllowList, JsonElement? Schema, string ResponseMode, int BodyLimitBytes, int FinalTimeoutSeconds, DateTimeOffset CreatedAt, DateTimeOffset RotatedAt);

/// <summary>A webhook just made or rotated, with its secret: the only time it is shown.</summary>
/// <param name="Webhook">The webhook.</param>
/// <param name="Secret">Its secret; null for the scheme <c>none</c>.</param>
public sealed record WebhookSecretDto(WebhookDto Webhook, string? Secret);

/// <summary>A call of a webhook, as its log keeps it.</summary>
/// <param name="At">When it came.</param>
/// <param name="Method">Its method.</param>
/// <param name="Source">The address it came from.</param>
/// <param name="Status">The status it was answered with.</param>
/// <param name="Outcome">What happened: <c>accepted</c>, <c>completed</c>, <c>unauthorized</c>, <c>invalid</c>, <c>refused</c> or <c>failed</c>.</param>
/// <param name="RunId">The run it started, if any.</param>
/// <param name="LatencyMs">How long the answer took.</param>
public sealed record WebhookCallDto(DateTimeOffset At, string Method, string Source, int Status, string Outcome, RunId? RunId, long LatencyMs);

/// <summary>How an agent is published for the public (FR-AGT-053).</summary>
/// <param name="Public">Whether its public page, widget and embed tokens are open; it needs a published version.</param>
/// <param name="ExposeInputs">Whether the page shows Begin's input form.</param>
public sealed record PublishSettingsDto(bool Public, bool ExposeInputs);

/// <summary>A published agent as its public page shows it.</summary>
/// <param name="Id">The agent's id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">Its description.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="Inputs">Begin's input form, when the agent exposes it: its fields as Begin declares them.</param>
public sealed record PublicAgentDto(AgentId Id, string Name, string? Description, string Kind, JsonElement? Inputs);

/// <summary>A request to issue an embed token for an agent.</summary>
/// <param name="AllowedOrigins">The origins of the pages that embed it.</param>
/// <param name="ExpiresAt">When the token stops working.</param>
public sealed record IssueAgentEmbedTokenRequest(IReadOnlyList<string> AllowedOrigins, DateTimeOffset ExpiresAt);


/// <summary>An agent the caller may run through the OpenAI-compatible API or a protocol adapter: published, and one they can see.</summary>
/// <param name="Id">The agent.</param>
/// <param name="Name">Its name.</param>
/// <param name="CreatedAt">When it was made.</param>
public sealed record RunnableAgentDto(AgentId Id, string Name, DateTimeOffset CreatedAt)
{
    /// <summary>What it does, as its author describes it; the Agent-to-Agent card shows it (WP-10.6).</summary>
    public string? Description { get; init; }
}

/// <summary>A run of a published agent started for a chat completion.</summary>
/// <param name="Run">The run.</param>
/// <param name="Session">The caller's session it belongs to, which a later completion continues.</param>
/// <param name="Events">Its events, until it rests.</param>
public sealed record AgentCompletionRun(RunId Run, Guid Session, IAsyncEnumerable<RunEventDto> Events);

/// <summary>
/// Published agents behind the OpenAI-compatible API (FR-API-010): the ones the caller may run, and runs of them as the
/// run routes start them, the caller's own, of the published version, with the key scope <c>agents:run</c>. The Agents
/// module implements it.
/// </summary>
public interface IAgentCompletions
{
    /// <summary>The published agents of the current workspace the caller may run; none for a key without <c>agents:run</c>.</summary>
    Task<IReadOnlyList<RunnableAgentDto>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Starts a run of the agent's published version with the user's message, in the session given or a new one.</summary>
    Task<Result<AgentCompletionRun>> StartAsync(AgentId agent, string query, Guid? session, CancellationToken cancellationToken);

    /// <summary>Records a finished run's answer in its session, as the run routes do once a run rests.</summary>
    Task RecordAsync(RunId run, CancellationToken cancellationToken);
}

/// <summary>A schedule that runs an agent (FR-AGT-052), or a change to one.</summary>
/// <param name="Cron">When it runs: a five-field cron expression, such as <c>0 9 * * 1-5</c>.</param>
public sealed record AgentScheduleRequest(string Cron)
{
    /// <summary>The time zone the expression is read in, such as <c>Europe/London</c>; UTC when left out.</summary>
    public string? TimeZone { get; init; }

    /// <summary>The run's query.</summary>
    public string? Query { get; init; }

    /// <summary>The values of Begin's fields.</summary>
    public System.Text.Json.JsonElement? Inputs { get; init; }

    /// <summary>What a run missed while no scheduler ran becomes: <c>skip</c> (the default), or <c>run_once</c>.</summary>
    public string? MissedRunPolicy { get; init; }

    /// <summary>Whether it runs; on when left out.</summary>
    public bool? Enabled { get; init; }
}

/// <summary>A schedule of an agent, its next run and how its last run went.</summary>
/// <param name="Id">Its id.</param>
/// <param name="AgentId">The agent.</param>
/// <param name="Cron">When it runs.</param>
/// <param name="TimeZone">The time zone it is read in.</param>
/// <param name="MissedRunPolicy">What a missed run becomes.</param>
/// <param name="Enabled">Whether it runs.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record AgentScheduleDto(Guid Id, string AgentId, string Cron, string TimeZone, string MissedRunPolicy, bool Enabled, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    /// <summary>The run's query.</summary>
    public string? Query { get; init; }

    /// <summary>The values of Begin's fields.</summary>
    public System.Text.Json.JsonElement? Inputs { get; init; }

    /// <summary>When it runs next, while it is enabled.</summary>
    public DateTimeOffset? NextRunAt { get; init; }

    /// <summary>When it last started a run.</summary>
    public DateTimeOffset? LastRunAt { get; init; }

    /// <summary>The run it last started.</summary>
    public string? LastRunId { get; init; }

    /// <summary>Why its last run did not start, or which run it skipped.</summary>
    public string? LastError { get; init; }
}


/// <summary>
/// A skill space (FR-TOOL-030): a folder of the file manager whose skills — each a folder with a <c>SKILL.md</c> and the
/// files beside it — are indexed, searchable, and attachable to an Agent node, whose model loads a skill when the task
/// needs it.
/// </summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name, unique in the workspace.</param>
/// <param name="FolderId">The folder of the file manager it is over.</param>
/// <param name="SkillCount">The skills its last indexing found.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="UpdatedAt">When it last changed.</param>
public sealed record SkillSpaceDto(Guid Id, string Name, Guid FolderId, int SkillCount, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    /// <summary>What it holds, in a sentence.</summary>
    public string? Description { get; init; }

    /// <summary>When it was last indexed.</summary>
    public DateTimeOffset? IndexedAt { get; init; }

    /// <summary>What its last indexing could not take, file by file.</summary>
    public IReadOnlyList<SkillIndexIssueDto> Issues { get; init; } = [];
}

/// <summary>A file the indexing of a skill space could not take, and why.</summary>
/// <param name="Path">The file's path under the space's folder.</param>
/// <param name="Message">Why it was not taken.</param>
public sealed record SkillIndexIssueDto(string Path, string Message);

/// <summary>A request to make a skill space over a folder of the file manager.</summary>
/// <param name="Name">Its name.</param>
/// <param name="FolderId">The folder.</param>
public sealed record CreateSkillSpaceRequest(string Name, Guid FolderId)
{
    /// <summary>What it holds, in a sentence.</summary>
    public string? Description { get; init; }
}

/// <summary>A change to a skill space: what is given changes.</summary>
public sealed record UpdateSkillSpaceRequest
{
    /// <summary>Its new name.</summary>
    public string? Name { get; init; }

    /// <summary>Its new description; empty to clear it.</summary>
    public string? Description { get; init; }
}

/// <summary>A skill of a skill space, as its index has it.</summary>
/// <param name="SpaceId">The skill space.</param>
/// <param name="Name">Its name, from the front matter of its <c>SKILL.md</c>.</param>
/// <param name="Description">What it does and when to use it.</param>
/// <param name="Folder">Its folder's path under the space's folder; empty for the space's folder itself.</param>
/// <param name="Resources">The files an agent may read, by their paths under the skill's folder.</param>
/// <param name="Scripts">The scripts an agent may run in the code sandbox, by their paths under the skill's folder.</param>
public sealed record SkillDto(Guid SpaceId, string Name, string Description, string Folder, IReadOnlyList<string> Resources, IReadOnlyList<string> Scripts)
{
    /// <summary>The licence its front matter names.</summary>
    public string? License { get; init; }

    /// <summary>What it needs to run, as its front matter says.</summary>
    public string? Compatibility { get; init; }

    /// <summary>Its instructions, the body of its <c>SKILL.md</c>; only when one skill is asked for.</summary>
    public string? Instructions { get; init; }
}

/// <summary>A skill that a search found, with how well it matches.</summary>
/// <param name="SpaceId">Its skill space.</param>
/// <param name="SpaceName">The space's name.</param>
/// <param name="Name">The skill's name.</param>
/// <param name="Description">Its description.</param>
/// <param name="Score">How well it matches the query: higher is better.</param>
public sealed record SkillHitDto(Guid SpaceId, string SpaceName, string Name, string Description, double Score);
