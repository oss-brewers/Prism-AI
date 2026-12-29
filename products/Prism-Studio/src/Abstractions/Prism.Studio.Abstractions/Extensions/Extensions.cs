using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Plans;

namespace Prism.Studio.Extensions;

/// <summary>A source of tools for the runtime pack (L01, section 8; L05, section 7): makes the function a tool plan describes. The
/// function's name, description and schema are always the plan's.</summary>
public interface IToolSource
{
    /// <summary>The source's kind, as a tool plan names it: <c>http</c>, <c>builtin</c>, or an extension's.</summary>
    string Kind { get; }

    /// <summary>The JSON Schema of the source's settings.</summary>
    JsonElement SettingsSchema { get; }

    /// <summary>Makes the function for one run.</summary>
    ValueTask<AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct);

    /// <summary>Tries the tool with its test arguments; never returns a secret or more than 2,000 characters of a body.</summary>
    ValueTask<ToolTestResult> TestAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct);

    /// <summary>What is wrong with a tool's registration beyond its settings' schema, such as an argument that the settings do not place
    /// (T8.2); empty when nothing is. The catalogue refuses a registration with a fault, so that a run never meets it.</summary>
    IReadOnlyList<string> Check(ToolPlan tool) => [];

    /// <summary>The tools this source offers ready-made, which the catalogue seeds for each workspace as rows that can be disabled and not
    /// edited (T8.2).</summary>
    IReadOnlyList<BuiltinTool> BuiltIns => [];
}

/// <summary>A ready-made tool of a source, as the catalogue seeds it.</summary>
/// <param name="Slug">Its slug in the catalogue.</param>
/// <param name="Settings">The source's settings for it.</param>
/// <param name="Descriptor">What the model sees, and how the tool is governed.</param>
public sealed record BuiltinTool(string Slug, JsonElement Settings, ToolDescriptorPlan Descriptor);

/// <summary>What a tool source is given for one run.</summary>
public sealed record ToolActivation(WorkspaceId Workspace, IServiceProvider Services)
{
    /// <summary>The run, when there is one.</summary>
    public RunId? Run { get; init; }

    /// <summary>The agent whose run it is, when there is one.</summary>
    public string? Agent { get; init; }

    /// <summary>Reads a credential by name at the moment of use.</summary>
    public Func<string, CancellationToken, ValueTask<string>>? ReadCredential { get; init; }
}

/// <summary>The outcome of trying a tool.</summary>
public sealed record ToolTestResult(bool Succeeded, string Message)
{
    /// <summary>The HTTP status, for a tool that calls one.</summary>
    public int? Status { get; init; }
}

/// <summary>A guardrail of the pack, made from its settings (L05, section 8).</summary>
public interface IGuardrailFactory
{
    /// <summary>The guardrail's identifier, such as <c>pii.mask</c>.</summary>
    string Id { get; }

    /// <summary>The name people see.</summary>
    string DisplayName { get; }

    /// <summary>The JSON Schema of its settings.</summary>
    JsonElement SettingsSchema { get; }

    /// <summary>The stages it can guard: <c>input</c>, <c>toolCall</c>, <c>output</c>.</summary>
    IReadOnlyList<string> Stages { get; }

    /// <summary>Makes the guardrail: an input, tool-call or output guardrail of Prism-Agents.</summary>
    object Create(JsonElement settings, GuardrailActivation activation);
}

/// <summary>What a guardrail factory is given.</summary>
public sealed record GuardrailActivation(WorkspaceId Workspace, IServiceProvider Services)
{
    /// <summary>The run, when there is one.</summary>
    public RunId? Run { get; init; }

    /// <summary>The identifier the guardrail answers to: <c>&lt;id&gt;@&lt;hash prefix&gt;</c>, so that an audit record names the exact settings
    /// (L05, section 8); the factory's identifier when null.</summary>
    public string? Id { get; init; }

    /// <summary>What the guardrail does on a finding that it may either change or block: <c>block</c>, <c>change</c> or <c>escalate</c>.</summary>
    public string OnFinding { get; init; } = "block";

    /// <summary>The JSON Schema of the agent's declared output, for a guardrail that checks the answer against it.</summary>
    public System.Text.Json.JsonElement? OutputSchema { get; init; }
}

/// <summary>A source of solution templates for the gallery (STU-EXT-3; T12.2): Studio's built-in templates, an extension package's, or the files an
/// operator names in <c>Prism:Studio:Gallery:Files</c>.</summary>
public interface ISolutionTemplateSource
{
    /// <summary>The templates.</summary>
    IReadOnlyList<SolutionTemplate> Templates { get; }
}

/// <summary>A solution template: a solution package (the archive <c>POST /solutions/{solution}:export</c> writes) with what it requires of a
/// deployment. Creating a solution from it is an import of the package.</summary>
/// <param name="Id">Its identifier in the gallery: lower case words joined by hyphens, unique across the deployment's sources.</param>
/// <param name="Name">The name people see.</param>
/// <param name="Description">What it is for.</param>
public sealed record SolutionTemplate(string Id, string Name, string Description)
{
    /// <summary>The capabilities it needs, such as <c>context</c>: a deployment that lacks one does not list it.</summary>
    public IReadOnlyList<string> Requires { get; init; } = [];

    /// <summary>The gallery's group for it, such as <c>agents</c>, <c>teams</c> or <c>knowledge</c>.</summary>
    public string Category { get; init; } = "general";

    /// <summary>Opens the package.</summary>
    public required Func<Stream> OpenPackage { get; init; }
}

/// <summary>One entry point for an extension package (L01, section 8).</summary>
public interface IStudioPlugin
{
    /// <summary>The package's identifier.</summary>
    string Id { get; }

    /// <summary>Registers what the package adds.</summary>
    void Register(StudioPluginBuilder builder);
}

/// <summary>What a plugin can add: tool sources, guardrails, templates and, from T9.6, chat platforms. Node types and containers are added by the
/// node pack's extensions of this builder (<c>AddNode</c> and <c>AddContainer</c> in <c>Prism.Studio.Nodes</c>), whose contracts live there.</summary>
public sealed class StudioPluginBuilder(IServiceCollection services)
{
    /// <summary>The host's services.</summary>
    public IServiceCollection Services { get; } = services ?? throw new ArgumentNullException(nameof(services));

    /// <summary>Adds a tool source.</summary>
    public StudioPluginBuilder AddToolSource<T>()
        where T : class, IToolSource
    {
        Services.AddSingleton<IToolSource, T>();
        return this;
    }

    /// <summary>Adds a guardrail.</summary>
    public StudioPluginBuilder AddGuardrail<T>()
        where T : class, IGuardrailFactory
    {
        Services.AddSingleton<IGuardrailFactory, T>();
        return this;
    }

    /// <summary>Adds a chat platform (T9.6; L07, section 10).</summary>
    public StudioPluginBuilder AddChannel<T>()
        where T : class, IChatChannel
    {
        Services.AddSingleton<IChatChannel, T>();
        return this;
    }

    /// <summary>Adds solution templates.</summary>
    public StudioPluginBuilder AddTemplates<T>()
        where T : class, ISolutionTemplateSource
    {
        Services.AddSingleton<ISolutionTemplateSource, T>();
        return this;
    }
}
