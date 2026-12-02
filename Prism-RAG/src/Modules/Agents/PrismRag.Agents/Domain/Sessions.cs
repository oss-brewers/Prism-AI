using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Domain;

/// <summary>
/// A session of an agent (table <c>agent_sessions</c>; FR-AGT-046): one user's conversation with it. It keeps the
/// conversation variables its runs leave, the framework's state of its agent nodes, and its messages, numbered in order.
/// It is its user's alone; a deleted one is gone, with its messages and attachments.
/// </summary>
internal sealed class AgentSession : IWorkspaceOwned
{
    public const int MaximumTitleLength = 200;

    public AgentSession(Guid id, WorkspaceId workspaceId, AgentId agentId, UserId userId, string title, DateTimeOffset now)
    {
        Id = id;
        WorkspaceId = workspaceId;
        AgentId = agentId;
        UserId = userId;
        Title = Clip(title);
        CreatedAt = Agent.Stored(now);
        UpdatedAt = CreatedAt;
    }

    private AgentSession()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public AgentId AgentId { get; private set; }

    public UserId UserId { get; private set; }

    /// <summary>Who the session is for when an embed, a webhook or a channel started it; null for a member's own.</summary>
    public string? ExternalUser { get; private set; }

    /// <summary>Marks whom the session is for, when no member started it.</summary>
    public void External(string? externalUser) => ExternalUser = externalUser;

    public string Title { get; private set; } = string.Empty;

    /// <summary>The conversation variables, a JSON object.</summary>
    public string Variables { get; private set; } = "{}";

    /// <summary>The framework's state of the session's agent nodes, a JSON object by node.</summary>
    public string SessionState { get; private set; } = "{}";

    /// <summary>The channel conversation the session mirrors (WP-8).</summary>
    public string? ChannelRef { get; private set; }

    /// <summary>The runs it had.</summary>
    public int Turns { get; private set; }

    /// <summary>The number the next message takes.</summary>
    public int NextSeq { get; private set; } = 1;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>A title from a message: its first line, cut to the longest title.</summary>
    public static string TitleOf(string? text, string fallback)
    {
        var line = text?.Split('\n', 2)[0].Trim();
        return string.IsNullOrEmpty(line) ? fallback : Clip(line);
    }

    /// <summary>Renames the session; an empty title is refused.</summary>
    public bool Rename(string title, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        Title = Clip(title.Trim());
        UpdatedAt = Agent.Stored(now);
        return true;
    }

    /// <summary>A message of the session, numbered next.</summary>
    public SessionMessage Message(Guid id, string role, string content, RunId? run, IReadOnlyList<Guid> attachments, DateTimeOffset now)
    {
        var message = new SessionMessage(id, WorkspaceId, Id, NextSeq++, role, content, run, attachments, Agent.Stored(now));
        UpdatedAt = message.CreatedAt;
        return message;
    }

    /// <summary>A run of the session began.</summary>
    public void Began(DateTimeOffset now)
    {
        Turns++;
        UpdatedAt = Agent.Stored(now);
    }

    /// <summary>Keeps the conversation variables a run set, over those the session had.</summary>
    public void Remember(IReadOnlyDictionary<string, JsonElement> variables, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(variables);
        if (variables.Count == 0)
        {
            return;
        }

        var current = JsonNode.Parse(Variables)!.AsObject();
        foreach (var (key, value) in variables)
        {
            current[key] = JsonNode.Parse(value.GetRawText());
        }

        Variables = current.ToJsonString();
        UpdatedAt = Agent.Stored(now);
    }

    /// <summary>The framework's state an agent node saved under a key, or null.</summary>
    public JsonElement? StateOf(string key)
    {
        using var document = JsonDocument.Parse(SessionState);
        return document.RootElement.TryGetProperty(key, out var state) ? state.Clone() : null;
    }

    /// <summary>Saves the framework's state of an agent node under a key.</summary>
    public void SaveState(string key, JsonElement state, DateTimeOffset now)
    {
        var current = JsonNode.Parse(SessionState)!.AsObject();
        current[key] = JsonNode.Parse(state.GetRawText());
        SessionState = current.ToJsonString();
        UpdatedAt = Agent.Stored(now);
    }

    public void Delete(DateTimeOffset now) => DeletedAt ??= Agent.Stored(now);

    private static string Clip(string text) => text.Length <= MaximumTitleLength ? text : text[..MaximumTitleLength];
}

/// <summary>A message of a session (table <c>session_messages</c>): what the user asked, or what a run answered.</summary>
internal sealed class SessionMessage : IWorkspaceOwned
{
    public const string User = "user";

    public const string Assistant = "assistant";

    public SessionMessage(Guid id, WorkspaceId workspaceId, Guid sessionId, int seq, string role, string content, RunId? runId, IReadOnlyList<Guid> attachments, DateTimeOffset createdAt)
    {
        Id = id;
        WorkspaceId = workspaceId;
        SessionId = sessionId;
        Seq = seq;
        Role = role;
        Content = content;
        RunId = runId;
        Attachments = [.. attachments];
        CreatedAt = createdAt;
    }

    private SessionMessage()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public Guid SessionId { get; private set; }

    public int Seq { get; private set; }

    public string Role { get; private set; } = User;

    public string Content { get; private set; } = string.Empty;

    public RunId? RunId { get; private set; }

    public List<Guid> Attachments { get; private set; } = [];

    public DateTimeOffset CreatedAt { get; private set; }
}

/// <summary>
/// A file given to an agent's runs (table <c>attachments</c>; FR-AGT-054). It is kept with the session of the run that
/// took it, and removed with that session; one no run took is removed when it expires. It is never added to a dataset.
/// </summary>
internal sealed class Attachment : IWorkspaceOwned
{
    /// <summary>The owner kind of an attachment uploaded for an agent's next run.</summary>
    public const string AgentOwner = "agent";

    /// <summary>The owner kind of an attachment a session keeps.</summary>
    public const string SessionOwner = "agent_session";

    public const int MaximumNameLength = 255;

    public Attachment(Guid id, WorkspaceId workspaceId, AgentId agentId, UserId createdBy, string name, string mediaType, long sizeBytes, string blobKey, DateTimeOffset now, DateTimeOffset expiresAt)
    {
        Id = id;
        WorkspaceId = workspaceId;
        OwnerKind = AgentOwner;
        OwnerId = agentId.Value;
        AgentId = agentId;
        CreatedBy = createdBy;
        Name = name.Length <= MaximumNameLength ? name : name[..MaximumNameLength];
        MediaType = mediaType;
        SizeBytes = sizeBytes;
        BlobKey = blobKey;
        CreatedAt = Agent.Stored(now);
        ExpiresAt = Agent.Stored(expiresAt);
    }

    private Attachment()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    /// <summary><see cref="AgentOwner"/> or <see cref="SessionOwner"/>.</summary>
    public string OwnerKind { get; private set; } = AgentOwner;

    /// <summary>The agent's id, or the session's.</summary>
    public Guid OwnerId { get; private set; }

    public AgentId AgentId { get; private set; }

    public UserId CreatedBy { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string MediaType { get; private set; } = "application/octet-stream";

    public long SizeBytes { get; private set; }

    public string BlobKey { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When it is removed; null once a session keeps it.</summary>
    public DateTimeOffset? ExpiresAt { get; private set; }

    /// <summary>The session that keeps it, if one does.</summary>
    public Guid? Session => OwnerKind == SessionOwner ? OwnerId : null;

    /// <summary>A session keeps the attachment from now on, until it is deleted.</summary>
    public void KeepWith(Guid session)
    {
        OwnerKind = SessionOwner;
        OwnerId = session;
        ExpiresAt = null;
    }
}

/// <summary>
/// A named credential of a workspace for tools (FR-TOOL-002, NFR-SEC-004): its value is in the secret store, revealed
/// only into a tool's activation context for a run, and never placed in prompts, state, events or logs.
/// </summary>
internal sealed class ToolCredential : IWorkspaceOwned
{
    public const int MaximumNameLength = 100;

    public const int MaximumKindLength = 50;

    public ToolCredential(Guid id, WorkspaceId workspaceId, string name, string kind, string secretRef, UserId createdBy, DateTimeOffset now)
    {
        Id = id;
        WorkspaceId = workspaceId;
        Name = name;
        Kind = kind;
        SecretRef = secretRef;
        CreatedBy = createdBy;
        CreatedAt = Agent.Stored(now);
        UpdatedAt = CreatedAt;
    }

    private ToolCredential()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string Kind { get; private set; } = string.Empty;

    /// <summary>The reference of the value in the secret store.</summary>
    public string SecretRef { get; private set; } = string.Empty;

    public UserId CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public void Rename(string name, DateTimeOffset now)
    {
        Name = name;
        UpdatedAt = Agent.Stored(now);
    }

    public void Replace(string secretRef, DateTimeOffset now)
    {
        SecretRef = secretRef;
        UpdatedAt = Agent.Stored(now);
    }
}

/// <summary>
/// An MCP server of a workspace (FR-TOOL-010): its transport and address or command, the secret references of its
/// headers, and its tools' settings, as JSON.
/// </summary>
internal sealed class McpServer : IWorkspaceOwned
{
    public const int MaximumNameLength = 100;

    public McpServer(Guid id, WorkspaceId workspaceId, string name, string transport, UserId createdBy, DateTimeOffset now)
    {
        Id = id;
        WorkspaceId = workspaceId;
        Name = name;
        Transport = transport;
        CreatedBy = createdBy;
        CreatedAt = Agent.Stored(now);
        UpdatedAt = CreatedAt;
    }

    private McpServer()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public string Name { get; set; } = string.Empty;

    public string Transport { get; private set; } = string.Empty;

    public string? Url { get; set; }

    public string? Command { get; set; }

    /// <summary>The command's arguments, a JSON array.</summary>
    public string Arguments { get; set; } = "[]";

    /// <summary>The headers, a JSON object of each name and the reference of its value in the secret store.</summary>
    public string Headers { get; set; } = "{}";

    /// <summary>The tools' settings, a JSON object by tool name.</summary>
    public string Tools { get; set; } = "{}";

    public UserId CreatedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public void Touch(DateTimeOffset now) => UpdatedAt = Agent.Stored(now);
}

