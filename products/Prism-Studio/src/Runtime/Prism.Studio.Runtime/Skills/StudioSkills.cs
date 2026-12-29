using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Sandbox;
using Prism.Agents.Tools;
using Prism.Studio.Artefacts;
using Prism.Studio.Plans;
using AgentsToolDescriptor = Prism.Agents.Tools.ToolDescriptor;

namespace Prism.Studio.Runtime.Skills;

/// <summary>The skills of an agent's plan (T8.4; L05, section 8; STU-DEP-8): Prism-Agents has no skills in its definition yet, so the agent
/// builder attaches them as a context provider, which tells the model each skill's name and description, and as three tools of the agent's own,
/// with which the model loads a skill, reads a resource or runs a script when it needs to. Prism-Agents drops any tool a context provider
/// supplies (its SEC-2), so the tools are the agent's, each with its risk declared: loading and reading need no approval; a script is
/// <c>StateChanging</c>, follows the tenant's approval policy for that risk, needs a sandbox, and is not offered without one.</summary>
public static class StudioSkills
{
    /// <summary>The context provider's key among an agent's providers.</summary>
    public const string ProviderKey = "studio.skills";

    /// <summary>The tool that loads a skill's instructions.</summary>
    public const string LoadSkillTool = AgentSkillsProvider.LoadSkillToolName;

    /// <summary>The tool that reads a resource of a skill.</summary>
    public const string ReadResourceTool = AgentSkillsProvider.ReadSkillResourceToolName;

    /// <summary>The tool that runs a script of a skill in the agent's sandbox.</summary>
    public const string RunScriptTool = AgentSkillsProvider.RunSkillScriptToolName;

    /// <summary>The provider of a plan's skills, over the artefact reader's blob interface; scripts run only where the plan has a sandbox.</summary>
    /// <param name="workspace">The workspace whose blobs hold the skills.</param>
    /// <param name="skills">The plan's skills, each at its pinned version.</param>
    /// <param name="sandbox">The plan's sandbox; without one, no script is offered.</param>
    /// <param name="blobs">The artefact reader.</param>
    /// <param name="time">The clock of the scripts' sandbox sessions.</param>
    /// <returns>The provider, whose <see cref="StudioSkillsProvider.Tools"/> the builder adds to the agent.</returns>
    public static StudioSkillsProvider ProviderFor(WorkspaceId workspace, IReadOnlyList<SkillPlan> skills, SandboxPlan? sandbox, IPublishedArtifactReader blobs,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(skills);
        ArgumentNullException.ThrowIfNull(blobs);
        var source = new StudioSkillsSource(workspace, skills, blobs, sandbox is null ? null : new SkillScriptRunner(workspace, sandbox, time ?? TimeProvider.System));
        return new StudioSkillsProvider(source);
    }
}

/// <summary>Tells the model, once per run, the skills it may load: each one's name and description, from the plan alone, so that nothing of a
/// skill's body is read until the model asks for it.</summary>
public sealed class StudioSkillsProvider : AIContextProvider
{
    internal StudioSkillsProvider(StudioSkillsSource source)
    {
        Source = source;
        Tools = new StudioSkillToolProvider(source);
    }

    /// <summary>The source of the skills.</summary>
    public StudioSkillsSource Source { get; }

    /// <summary>The skills' tools, which the builder adds to the agent.</summary>
    public IToolProvider Tools { get; }

    /// <inheritdoc />
    public override IReadOnlyList<string> StateKeys => [StudioSkills.ProviderKey];

    /// <inheritdoc />
    protected override async ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        var skills = await Source.GetSkillsAsync(new AgentSkillsSourceContext(context.Agent, context.Session), cancellationToken);
        if (skills.Count == 0)
        {
            return new AIContext();
        }

        var text = new StringBuilder("You have skills: folders of instructions and files for particular tasks. When a task matches a skill's description, call ")
            .Append(StudioSkills.LoadSkillTool).Append(" with its name before you act, then follow what it says; read a file it lists with ")
            .Append(StudioSkills.ReadResourceTool);
        text.Append(Source.RunsScripts ? $", and run a script it lists with {StudioSkills.RunScriptTool}." : ". Scripts cannot run for this agent: it has no sandbox.");
        text.Append("\n<available_skills>");
        foreach (var skill in skills)
        {
            text.Append("\n<skill><name>").Append(skill.Frontmatter.Name).Append("</name><description>").Append(skill.Frontmatter.Description).Append("</description></skill>");
        }

        text.Append("\n</available_skills>");
        return new AIContext { Instructions = text.ToString() };
    }
}

/// <summary>The framework's skills source over Studio's store (L05, section 8): the moved <c>FileManagerSkillsSource</c>, reading a skill's pinned
/// version through the artefact reader's blob interface in place of a folder of Prism-RAG's file manager. Listing reads nothing: the names and
/// descriptions are the plan's. A skill's list of files is the blob whose hash is its version, and is checked against it.</summary>
public sealed class StudioSkillsSource : AgentSkillsSource
{
    private readonly IReadOnlyList<StudioSkill> _skills;

    internal StudioSkillsSource(WorkspaceId workspace, IReadOnlyList<SkillPlan> skills, IPublishedArtifactReader blobs, SkillScriptRunner? scripts)
    {
        Workspace = workspace;
        Scripts = scripts;
        _skills = [.. skills.OrderBy(s => s.Name, StringComparer.Ordinal).Select(s => new StudioSkill(s, this, blobs))];
    }

    /// <summary>The workspace whose blobs hold the skills.</summary>
    public WorkspaceId Workspace { get; }

    /// <summary>Whether scripts run: only where the agent has a sandbox.</summary>
    public bool RunsScripts => Scripts is not null;

    internal SkillScriptRunner? Scripts { get; }

    /// <inheritdoc />
    public override Task<IList<AgentSkill>> GetSkillsAsync(AgentSkillsSourceContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult<IList<AgentSkill>>([.. _skills]);

    /// <summary>A skill of the plan by its name, or null.</summary>
    public StudioSkill? Find(string name) => _skills.FirstOrDefault(s => string.Equals(s.Frontmatter.Name, name, StringComparison.Ordinal));
}

/// <summary>A skill at its pinned version, read a piece at a time when the model asks.</summary>
public sealed class StudioSkill : AgentSkill
{
    private readonly StudioSkillsSource _source;
    private readonly IPublishedArtifactReader _blobs;
    private IReadOnlyList<SkillFileEntry>? _files;
    private string? _content;

    internal StudioSkill(SkillPlan plan, StudioSkillsSource source, IPublishedArtifactReader blobs)
    {
        Plan = plan;
        _source = source;
        _blobs = blobs;
        Frontmatter = new AgentSkillFrontmatter(plan.Name, string.IsNullOrWhiteSpace(plan.Description) ? plan.Name : plan.Description);
    }

    /// <summary>What the plan names.</summary>
    public SkillPlan Plan { get; }

    /// <inheritdoc />
    public override AgentSkillFrontmatter Frontmatter { get; }

    /// <summary>The files of the version, from the blob whose hash is the version.</summary>
    /// <exception cref="ToolException">The list is not in the store, or does not hash to the version.</exception>
    public async ValueTask<IReadOnlyList<SkillFileEntry>> FilesAsync(CancellationToken ct)
    {
        if (_files is not null)
        {
            return _files;
        }

        var list = await ReadAsync(Plan.Version, ct) ?? throw new ToolException($"The skill {Plan.Name} at its pinned version is not in Studio's store.", "skill.missing");
        if (SkillFormat.VersionOf(list) != Plan.Version)
        {
            throw new ToolException($"The skill {Plan.Name}'s list does not match its pinned version.", "skill.corrupt");
        }

        _files = SkillFormat.ReadVersionList(list);
        return _files;
    }

    /// <inheritdoc />
    public override async ValueTask<string> GetContentAsync(CancellationToken cancellationToken = default)
    {
        if (_content is not null)
        {
            return _content;
        }

        var files = await FilesAsync(cancellationToken);
        var document = (files.FirstOrDefault(f => f.Path == SkillFormat.FileName) is { } entry ? await ReadAsync(entry.BlobHash, cancellationToken) : null) ?? throw new ToolException($"The skill {Plan.Name} has no {SkillFormat.FileName} in Studio's store.", "skill.missing");

        var content = new StringBuilder(SkillFormat.Body(Encoding.UTF8.GetString(document)).Trim());
        var resources = files.Where(f => SkillFormat.RoleOf(f.Path) == SkillFormat.ResourceRole).ToList();
        if (resources.Count > 0)
        {
            content.Append("\n\nResources, read with ").Append(StudioSkills.ReadResourceTool).Append(":\n");
            content.AppendJoin('\n', resources.Select(r => "- " + r.Path));
        }

        var scripts = files.Where(f => SkillFormat.RoleOf(f.Path) == SkillFormat.ScriptRole).ToList();
        if (scripts.Count > 0 && _source.RunsScripts)
        {
            content.Append("\n\nScripts, run with ").Append(StudioSkills.RunScriptTool).Append(" in the sandbox; their arguments are given to the script as named inputs:\n");
            content.AppendJoin('\n', scripts.Select(s => "- " + s.Path));
        }

        _content = content.ToString();
        return _content;
    }

    /// <inheritdoc />
    public override async ValueTask<AgentSkillResource?> GetResourceAsync(string name, CancellationToken cancellationToken = default)
    {
        var files = await FilesAsync(cancellationToken);
        return files.FirstOrDefault(f => f.Path == name && SkillFormat.RoleOf(f.Path) == SkillFormat.ResourceRole) is { } file ? new StudioSkillResource(this, file) : null;
    }

    /// <inheritdoc />
    public override async ValueTask<AgentSkillScript?> GetScriptAsync(string name, CancellationToken cancellationToken = default)
    {
        if (_source.Scripts is null)
        {
            return null;
        }

        var files = await FilesAsync(cancellationToken);
        return files.FirstOrDefault(f => f.Path == name && SkillFormat.RoleOf(f.Path) == SkillFormat.ScriptRole) is { } file ? new StudioSkillScript(this, file, _source.Scripts) : null;
    }

    internal async ValueTask<byte[]?> ReadAsync(string hash, CancellationToken ct)
    {
        await using var stream = await _blobs.OpenBlobAsync(_source.Workspace, hash, ct);
        if (stream is null)
        {
            return null;
        }

        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, ct);
        return copy.ToArray();
    }
}

/// <summary>A file of a skill the model may read: text as it is, anything else as base64.</summary>
internal sealed class StudioSkillResource(StudioSkill skill, SkillFileEntry file) : AgentSkillResource(file.Path)
{
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public override async Task<object?> ReadAsync(IServiceProvider? serviceProvider = null, CancellationToken cancellationToken = default)
    {
        var bytes = await skill.ReadAsync(file.BlobHash, cancellationToken) ?? throw new ToolException($"The resource {Name} of the skill {skill.Plan.Name} is not in Studio's store.", "skill.missing");
        try
        {
            return Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return $"base64:{Convert.ToBase64String(bytes)}";
        }
    }
}

/// <summary>A script of a skill, run in the agent's sandbox.</summary>
internal sealed class StudioSkillScript(StudioSkill skill, SkillFileEntry file, SkillScriptRunner runner) : AgentSkillScript(file.Path)
{
    public override async Task<object?> RunAsync(AgentSkill skill1, JsonElement? arguments, IServiceProvider? serviceProvider, CancellationToken cancellationToken = default) =>
        await runner.RunAsync(skill, file, arguments, serviceProvider ?? throw new ToolException("A skill's script runs inside a run.", "skill.no_run"), cancellationToken);
}

/// <summary>What a skill's script produced in the sandbox, as the model reads it.</summary>
/// <param name="ExitCode">Its exit status; 0 is success.</param>
/// <param name="Output">What it wrote to standard output.</param>
/// <param name="Errors">What it wrote to standard error.</param>
/// <param name="Result">The value it returned, if any.</param>
/// <param name="TimedOut">Whether it was stopped for running too long.</param>
public sealed record SkillScriptResult(int ExitCode, string Output, string Errors, JsonElement? Result, bool TimedOut);

/// <summary>Runs a skill's script in a sandbox of the agent's profile: a new sandbox for each call, into which the skill's files are copied at their
/// paths, so that nothing a script changes outlives the call or reaches the skill; the sandbox is ended with the call. The model's arguments are
/// the script's named inputs.</summary>
internal sealed class SkillScriptRunner(WorkspaceId workspace, SandboxPlan sandbox, TimeProvider time)
{
    public async Task<SkillScriptResult> RunAsync(StudioSkill skill, SkillFileEntry script, JsonElement? arguments, IServiceProvider services, CancellationToken ct)
    {
        var language = SkillFormat.ScriptLanguageOf(script.Path) ?? throw new ToolException($"The file {script.Path} is not a script.", "skill.not_script");
        var provider = services.GetServices<ISandboxProvider>().FirstOrDefault(p => p.Descriptor.Runs(language))
                       ?? throw new ToolException($"The script {script.Path} was not run: no sandbox of this host runs {language}.", "skill.no_sandbox");
        var tenant = new Prism.Agents.Tenancy.TenantId(workspace.Value);
        var session = Prism.Agents.SessionId.New(time);
        var spec = new SandboxSpec(tenant, session, language, Enum.Parse<SandboxIsolation>(sandbox.Isolation), Limits(), Network(), TimeSpan.FromMinutes(1));
        var files = await skill.FilesAsync(ct);
        var code = await skill.ReadAsync(script.BlobHash, ct) ?? throw new ToolException($"The script {script.Path} is not in Studio's store.", "skill.missing");
        var inputs = arguments is { ValueKind: JsonValueKind.Object } given
            ? given.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal)
            : [];
        SandboxExecution execution;
        try
        {
            await using (var box = await provider.AcquireAsync(spec, ct))
            {
                foreach (var file in files.Where(f => f.Path != SkillFormat.FileName))
                {
                    var bytes = await skill.ReadAsync(file.BlobHash, ct) ?? throw new ToolException($"The file {file.Path} of the skill {skill.Plan.Name} is not in Studio's store.", "skill.missing");
                    await using var content = new MemoryStream(bytes, writable: false);
                    await box.CopyInAsync(file.Path, content, bytes.Length, ct);
                }

                execution = await box.ExecuteAsync(new SandboxRequest(language, Encoding.UTF8.GetString(code)) { Inputs = inputs }, ct);
            }
        }
        finally
        {
            await provider.EndSessionAsync(tenant, session, CancellationToken.None);
        }

        return new SkillScriptResult(execution.ExitCode, execution.StandardOutput, execution.StandardError, execution.Result, execution.TimedOut);
    }

    private SandboxLimits Limits() =>
        sandbox.Limits.ValueKind == JsonValueKind.Object && sandbox.Limits.EnumerateObject().Any()
            ? JsonSerializer.Deserialize<SandboxLimits>(sandbox.Limits.GetRawText(), PlanJson.Options) ?? SandboxLimits.Default
            : SandboxLimits.Default;

    private SandboxNetwork Network() => sandbox.AllowedDestinations.Count == 0
        ? SandboxNetwork.None
        : new SandboxNetwork { Destinations = [.. sandbox.AllowedDestinations.Select(d => SandboxDestination.TryParse(d, out var parsed) ? parsed : throw new ToolException($"'{d}' is not a sandbox destination.", "skill.bad_destination"))] };
}

/// <summary>The skills' tools, as one tool provider of the agent: <c>load_skill</c> and <c>read_skill_resource</c>, which only read, and
/// <c>run_skill_script</c>, state-changing and needing a sandbox, which is offered only when the plan has one.</summary>
internal sealed class StudioSkillToolProvider(StudioSkillsSource source) : IToolProvider
{
    public const string ProviderName = "studio.skills";

    private static readonly JsonElement LoadSchema = JsonElement.Parse("""
        {"type":"object","properties":{"skill":{"type":"string","description":"The skill's name."}},"required":["skill"],"additionalProperties":false}
        """);

    private static readonly JsonElement ReadSchema = JsonElement.Parse("""
        {"type":"object","properties":{"skill":{"type":"string","description":"The skill's name."},"resource":{"type":"string","description":"The resource's path, as the skill lists it."}},"required":["skill","resource"],"additionalProperties":false}
        """);

    private static readonly JsonElement RunSchema = JsonElement.Parse("""
        {"type":"object","properties":{"skill":{"type":"string","description":"The skill's name."},"script":{"type":"string","description":"The script's path, as the skill lists it."},"arguments":{"type":"object","description":"The script's named inputs."}},"required":["skill","script"],"additionalProperties":false}
        """);

    public string Name => ProviderName;

    public IReadOnlyList<AgentsToolDescriptor> Describe()
    {
        var tools = new List<AgentsToolDescriptor>
        {
            new() { Name = StudioSkills.LoadSkillTool, Description = "Loads a skill's instructions, with the files it lists.", ParameterSchema = LoadSchema, Risk = ToolRisk.ReadOnly, ParallelSafe = true },
            new() { Name = StudioSkills.ReadResourceTool, Description = "Reads a file of a skill.", ParameterSchema = ReadSchema, Risk = ToolRisk.ReadOnly, ParallelSafe = true },
        };
        if (source.RunsScripts)
        {
            tools.Add(new()
            {
                Name = StudioSkills.RunScriptTool,
                Description = "Runs a script of a skill in the agent's sandbox and answers what it printed and returned.",
                ParameterSchema = RunSchema,
                Risk = ToolRisk.StateChanging,
                RequiresSandbox = true,
                Timeout = TimeSpan.FromMinutes(3),
            });
        }

        return tools;
    }

    public ValueTask<IReadOnlyList<AIFunction>> CreateToolsAsync(ToolActivationContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var descriptors = Describe();
        var functions = new List<AIFunction>(descriptors.Count);
        foreach (var descriptor in descriptors)
        {
            functions.Add(new SkillFunction(descriptor, descriptor.Name switch
            {
                StudioSkills.LoadSkillTool => LoadAsync,
                StudioSkills.ReadResourceTool => ReadAsync,
                _ => (arguments, token) => RunAsync(arguments, context.Services, token),
            }));
        }

        return ValueTask.FromResult<IReadOnlyList<AIFunction>>(functions);
    }

    private async ValueTask<object?> LoadAsync(AIFunctionArguments arguments, CancellationToken ct) => await Skill(arguments).GetContentAsync(ct);

    private async ValueTask<object?> ReadAsync(AIFunctionArguments arguments, CancellationToken ct)
    {
        var skill = Skill(arguments);
        var name = Text(arguments, "resource");
        var resource = await skill.GetResourceAsync(name, ct) ?? throw new ToolException($"The skill {skill.Plan.Name} lists no resource '{name}'.", "skill.no_resource");
        return await resource.ReadAsync(null, ct);
    }

    private async ValueTask<object?> RunAsync(AIFunctionArguments arguments, IServiceProvider services, CancellationToken ct)
    {
        var skill = Skill(arguments);
        var name = Text(arguments, "script");
        var script = await skill.GetScriptAsync(name, ct) ?? throw new ToolException($"The skill {skill.Plan.Name} lists no script '{name}'.", "skill.no_script");
        JsonElement? given = arguments.TryGetValue("arguments", out var value) ? value switch
        {
            JsonElement element => element,
            null => null,
            var other => JsonSerializer.SerializeToElement(other),
        } : null;
        var context = ToolContext.From(arguments);
        return await script.RunAsync(skill, given, context?.Services ?? services, ct);
    }

    private StudioSkill Skill(AIFunctionArguments arguments)
    {
        var name = Text(arguments, "skill");
        return source.Find(name) ?? throw new ToolException($"The agent has no skill '{name}'.", "skill.unknown");
    }

    private sealed class SkillFunction(AgentsToolDescriptor descriptor, Func<AIFunctionArguments, CancellationToken, ValueTask<object?>> invoke) : AIFunction
    {
        public override string Name => descriptor.Name;

        public override string Description => descriptor.Description;

        public override JsonElement JsonSchema => descriptor.ParameterSchema;

        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) => invoke(arguments, cancellationToken);
    }

    private static string Text(AIFunctionArguments arguments, string name) =>
        arguments.TryGetValue(name, out var value) && value switch
        {
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            _ => null,
        } is { Length: > 0 } found
            ? found
            : throw new ToolException($"The call names no {name}.", Prism.Agents.AgentErrorCodes.ToolArgumentsInvalid);
}
