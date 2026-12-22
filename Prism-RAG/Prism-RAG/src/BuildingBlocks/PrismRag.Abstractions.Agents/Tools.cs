using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Sandbox;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Agents;

/// <summary>What a tool is, before it is created: enough to list it, to configure it and to decide whether it needs approval.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ToolDescriptor
{
    /// <summary>The name the model calls the tool by.</summary>
    public required string Name { get; init; }

    /// <summary>What the tool does, for the model and for the person who picks it.</summary>
    public required string Description { get; init; }

    /// <summary>The schema of its parameters.</summary>
    public JsonSchemaDocument ParameterSchema { get; init; } = JsonSchemaDocument.Empty;

    /// <summary>The schema of the settings a person gives it when adding it to an agent.</summary>
    public JsonSchemaDocument SettingsSchema { get; init; } = JsonSchemaDocument.Empty;

    /// <summary>The kinds of credential it needs, for example <c>api-key</c>.</summary>
    public IReadOnlyList<string> CredentialKinds { get; init; } = [];

    /// <summary>True when calling it changes something outside the run.</summary>
    public bool HasSideEffects { get; init; }

    /// <summary>True when a call waits for a person to approve it unless the agent is configured otherwise.</summary>
    public bool RequiresApprovalByDefault { get; init; }

    /// <summary>True when the tool runs code in the operator's sandbox, and is unavailable without one (FR-TOOL-022).</summary>
    public bool RequiresSandbox { get; init; }
}

/// <summary>
/// What the platform hands a tool provider when an agent node is activated: who the run is for, how the tool
/// was configured, and guarded means to reach the outside world. A tool never builds its own HTTP client and
/// never reads a secret store.
/// </summary>
public abstract class ToolActivationContext
{
    /// <summary>The workspace the run belongs to.</summary>
    public abstract WorkspaceId Workspace { get; }

    /// <summary>The run, when the tools are created for one.</summary>
    public abstract RunId? Run { get; }

    /// <summary>The user the run acts for, when there is one.</summary>
    public abstract UserId? User { get; }

    /// <summary>The settings of the tool on this agent node, as its settings schema describes them.</summary>
    public abstract JsonElement? Settings { get; }

    /// <summary>An HTTP client that refuses private and link-local addresses and applies the platform's limits.</summary>
    public abstract HttpClient HttpClient { get; }

    /// <summary>The sandbox, when one is configured.</summary>
    public abstract ICodeSandbox? Sandbox { get; }

    /// <summary>Returns the credential of the given kind that was resolved for this tool, or null when none was set.</summary>
    public abstract ValueTask<string?> GetCredentialAsync(string kind, CancellationToken cancellationToken);

    /// <summary>
    /// A service of the activation, such as the run's citation sources a retrieval tool registers its results with;
    /// null when the platform offers none of the type.
    /// </summary>
    public virtual object? GetService(Type serviceType) => null;
}

/// <summary>
/// Provides tools to agents. The tools are <see cref="AITool"/> instances, so anything the ecosystem
/// produces, the tools of an MCP server included, plugs in unchanged.
/// </summary>
public interface IAgentToolProvider
{
    /// <summary>Describes the tools without creating them.</summary>
    IReadOnlyList<ToolDescriptor> Describe();

    /// <summary>Creates the tools for one activation of an agent node.</summary>
    ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken);
}

/// <summary>
/// Tests a tool credential of one kind (FR-AGT-022): a database connection, for example, by connecting. A plugin
/// registers one per kind it can test; <c>POST /tool-credentials/{id}:test</c> runs it with the stored value.
/// </summary>
public interface IToolCredentialTester
{
    /// <summary>The kind of credential it tests, such as <c>database</c>.</summary>
    string Kind { get; }

    /// <summary>Tests a value of the kind; the result never repeats the value.</summary>
    Task<ToolCredentialTestResult> TestAsync(string value, CancellationToken cancellationToken);
}

/// <summary>How a credential's test went.</summary>
/// <param name="Succeeded">True when the credential worked.</param>
/// <param name="Message">What happened, without the credential.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ToolCredentialTestResult(bool Succeeded, string Message);

/// <summary>What the platform hands a context provider factory when an agent is built.</summary>
public abstract class ContextProviderActivationContext
{
    /// <summary>The workspace the agent belongs to.</summary>
    public abstract WorkspaceId Workspace { get; }

    /// <summary>The user the agent acts for, when there is one.</summary>
    public abstract UserId? User { get; }

    /// <summary>The settings of the provider on this agent.</summary>
    public abstract JsonElement? Settings { get; }

    /// <summary>The services of the run, for the provider's own dependencies.</summary>
    public abstract IServiceProvider Services { get; }
}

/// <summary>Contributes an <see cref="AIContextProvider"/> to agents: memory, knowledge, or anything else that adds to the context of a call.</summary>
public interface IContextProviderFactory
{
    /// <summary>The id an agent definition refers to the provider by.</summary>
    string Id { get; }

    /// <summary>Creates the provider for one agent.</summary>
    AIContextProvider Create(ContextProviderActivationContext context);
}
