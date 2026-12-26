using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Sandbox;

namespace PrismRag.AI.Skills;

/// <summary>
/// A skill of a skill space as its index describes it (FR-TOOL-030): the folder in the space that holds its
/// <c>SKILL.md</c>, the name and description of its front matter, and the files beside it that the agent may read
/// (resources) or run in the sandbox (scripts), each by its path under the skill's folder.
/// </summary>
/// <param name="SpaceId">The skill space.</param>
/// <param name="Name">The skill's name, unique in its space.</param>
/// <param name="Description">What it does and when to use it.</param>
/// <param name="Folder">The path of its folder under the space's folder; empty for the space's folder itself.</param>
public sealed record SkillDescriptor(Guid SpaceId, string Name, string Description, string Folder)
{
    /// <summary>The files an agent may read, by their paths under the skill's folder.</summary>
    public IReadOnlyList<string> Resources { get; init; } = [];

    /// <summary>The scripts an agent may run in the sandbox, by their paths under the skill's folder.</summary>
    public IReadOnlyList<string> Scripts { get; init; } = [];

    /// <summary>The licence its front matter names, if any.</summary>
    public string? License { get; init; }

    /// <summary>What it needs to run, as its front matter says, if anything.</summary>
    public string? Compatibility { get; init; }

    /// <summary>The path of a file of the skill under the space's folder.</summary>
    public string PathOf(string file) => Folder.Length == 0 ? file : $"{Folder}/{file}";
}

/// <summary>
/// The skill spaces an Agent node is given (WP-10.6), as the Agents module reads them from its index and the file manager:
/// the skills of the spaces, and the text of a file of a space. Each read is confined to the run's workspace.
/// </summary>
public interface ISkillSpaceReader
{
    /// <summary>The indexed skills of the spaces, those of a space that is not in the workspace left out.</summary>
    Task<IReadOnlyList<SkillDescriptor>> ListAsync(IReadOnlyList<Guid> spaces, CancellationToken cancellationToken);

    /// <summary>The text of a file of a space by its path under the space's folder, or null when there is none.</summary>
    Task<string?> ReadAsync(Guid space, string path, CancellationToken cancellationToken);
}

/// <summary>
/// The framework's skills source over skill spaces of the file manager (FR-TOOL-030, design document 04, section 2): the
/// skills provider tells the model each skill's name and description, and the model loads a skill's instructions, reads
/// a resource, or runs a script only when it calls for them. Nothing of a skill but its index entry is read until then.
/// A script runs only in the code sandbox the operator selected (<see cref="ISandboxAccess"/>), never in the host; with no
/// sandbox selected it does not run.
/// </summary>
public sealed class FileManagerSkillsSource(IReadOnlyList<Guid> spaces, ISkillSpaceReader reader, ISandboxAccess? sandboxes) : AgentSkillsSource
{
    /// <inheritdoc />
    public override async Task<IList<AgentSkill>> GetSkillsAsync(AgentSkillsSourceContext context, CancellationToken cancellationToken = default)
    {
        var found = await reader.ListAsync(spaces, cancellationToken).ConfigureAwait(false);

        // A name the model calls a skill by is unique: the first space given wins.
        return [.. found.GroupBy(skill => skill.Name, StringComparer.Ordinal).Select(group => (AgentSkill)new FileManagerSkill(group.First(), reader, sandboxes))];
    }

    /// <summary>
    /// The skills provider of an Agent node with skill spaces: loading a skill and reading its resources need no approval,
    /// as they only read; running a script asks for the approval of a person, as any tool that runs code may.
    /// </summary>
    public static AgentSkillsProvider ProviderFor(IReadOnlyList<Guid> spaces, ISkillSpaceReader reader, ISandboxAccess? sandboxes, ILoggerFactory? loggers = null) =>
        new(
            new FileManagerSkillsSource(spaces, reader, sandboxes),
            new AgentSkillsProviderOptions { DisableLoadSkillApproval = true, DisableReadSkillResourceApproval = true },
            loggers,
            ownsSource: true);
}

/// <summary>A skill of a skill space, read from the file manager when the model loads it.</summary>
internal sealed class FileManagerSkill(SkillDescriptor descriptor, ISkillSpaceReader reader, ISandboxAccess? sandboxes) : AgentSkill
{
    private string? _content;

    public SkillDescriptor Descriptor => descriptor;

    public override AgentSkillFrontmatter Frontmatter { get; } = new(descriptor.Name, descriptor.Description, descriptor.Compatibility) { License = descriptor.License };

    public override async ValueTask<string> GetContentAsync(CancellationToken cancellationToken = default)
    {
        if (_content is not null)
        {
            return _content;
        }

        var text = await reader.ReadAsync(descriptor.SpaceId, descriptor.PathOf(SkillDocument.FileName), cancellationToken).ConfigureAwait(false)
            ?? $"The skill {descriptor.Name} has no {SkillDocument.FileName} any more; index its space again.";
        var content = new StringBuilder(SkillDocument.Body(text).Trim());
        if (descriptor.Resources.Count > 0)
        {
            content.Append("\n\nResources, read with read_skill_resource:\n");
            content.AppendJoin('\n', descriptor.Resources.Select(resource => "- " + resource));
        }

        if (descriptor.Scripts.Count > 0)
        {
            content.Append("\n\nScripts, run with run_skill_script in the code sandbox; their arguments are given to the script as named inputs:\n");
            content.AppendJoin('\n', descriptor.Scripts.Select(script => "- " + script));
        }

        _content = content.ToString();
        return _content;
    }

    public override ValueTask<AgentSkillResource?> GetResourceAsync(string name, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<AgentSkillResource?>(descriptor.Resources.Contains(name, StringComparer.Ordinal) ? new FileManagerSkillResource(descriptor, name, reader) : null);

    public override ValueTask<AgentSkillScript?> GetScriptAsync(string name, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<AgentSkillScript?>(descriptor.Scripts.Contains(name, StringComparer.Ordinal) ? new SandboxSkillScript(descriptor, name, reader, sandboxes) : null);
}

/// <summary>A file of a skill the model may read, read from the file manager when it asks.</summary>
internal sealed class FileManagerSkillResource(SkillDescriptor descriptor, string name, ISkillSpaceReader reader) : AgentSkillResource(name)
{
    public override async Task<object?> ReadAsync(IServiceProvider? serviceProvider = null, CancellationToken cancellationToken = default) =>
        await reader.ReadAsync(descriptor.SpaceId, descriptor.PathOf(Name), cancellationToken).ConfigureAwait(false)
        ?? $"The resource {Name} is not in the skill's folder any more.";
}

/// <summary>
/// A script of a skill, run only in the code sandbox the operator selected (FR-TOOL-021, FR-TOOL-030): its text is read
/// from the file manager and sent to the sandbox in the language its extension names, the model's arguments as named
/// inputs. With no sandbox selected, or one that does not run the language, the script does not run and the model is told
/// why.
/// </summary>
internal sealed class SandboxSkillScript(SkillDescriptor descriptor, string name, ISkillSpaceReader reader, ISandboxAccess? sandboxes) : AgentSkillScript(name)
{
    public override async Task<object?> RunAsync(AgentSkill skill, JsonElement? arguments, IServiceProvider? serviceProvider, CancellationToken cancellationToken = default)
    {
        if (SkillScripts.LanguageOf(Name) is not { } language)
        {
            return $"The script {Name} is not in a language the sandbox runs.";
        }

        var sandbox = sandboxes is null ? null : await sandboxes.GetAsync(cancellationToken).ConfigureAwait(false);
        if (sandbox is null)
        {
            return $"The script {Name} was not run: no code sandbox is configured, and skill scripts run only in one.";
        }

        if (!sandbox.Descriptor.Languages.Contains(language, StringComparer.OrdinalIgnoreCase))
        {
            return $"The script {Name} was not run: the sandbox does not run {language}.";
        }

        if (await reader.ReadAsync(descriptor.SpaceId, descriptor.PathOf(Name), cancellationToken).ConfigureAwait(false) is not { } code)
        {
            return $"The script {Name} is not in the skill's folder any more.";
        }

        var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
        if (arguments is { ValueKind: JsonValueKind.Object } given)
        {
            foreach (var property in given.EnumerateObject())
            {
                inputs[property.Name] = property.Value.GetRawText();
            }
        }

        var result = await sandbox.ExecuteAsync(new SandboxRequest(language, code) { Inputs = inputs }, cancellationToken).ConfigureAwait(false);
        return new SkillScriptResult(result.ExitCode, result.StandardOutput, result.StandardError, result.Result, result.TimedOut);
    }
}

/// <summary>What a skill's script produced in the sandbox, as the model reads it.</summary>
/// <param name="ExitCode">Its exit status; 0 is success.</param>
/// <param name="Output">What it wrote to standard output.</param>
/// <param name="Errors">What it wrote to standard error.</param>
/// <param name="Result">The value it returned, as JSON, if any.</param>
/// <param name="TimedOut">Whether it was stopped for running too long.</param>
public sealed record SkillScriptResult(int ExitCode, string Output, string Errors, string? Result, bool TimedOut);

/// <summary>The scripts a skill may hold: the languages their extensions name.</summary>
public static class SkillScripts
{
    private static readonly Dictionary<string, string> _languages = new(StringComparer.OrdinalIgnoreCase)
    {
        [".py"] = "python",
        [".js"] = "javascript",
        [".mjs"] = "javascript",
    };

    /// <summary>The extensions of scripts, each with its language.</summary>
    public static IReadOnlyDictionary<string, string> Languages => _languages;

    /// <summary>The language of a script by its file's extension, or null when it is not a script.</summary>
    public static string? LanguageOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return _languages.TryGetValue(Path.GetExtension(path), out var language) ? language : null;
    }
}

/// <summary>
/// A <c>SKILL.md</c>: YAML front matter between two <c>---</c> lines, then the instructions in Markdown. The front matter
/// is read as flat <c>key: value</c> lines (a value may be quoted), which is all the fields of a skill need.
/// </summary>
public static class SkillDocument
{
    /// <summary>The file that holds a skill's front matter and instructions.</summary>
    public const string FileName = "SKILL.md";

    /// <summary>The fields of the front matter, keys in lower case; empty when there is none.</summary>
    public static IReadOnlyDictionary<string, string> FrontMatter(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length == 0 || lines[0].Trim() != "---")
        {
            return fields;
        }

        string? key = null;
        for (var index = 1; index < lines.Length && lines[index].Trim() != "---"; index++)
        {
            var line = lines[index];
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0 && !char.IsWhiteSpace(line[0]))
            {
                key = line[..colon].Trim();
                fields[key] = Unquote(line[(colon + 1)..].Trim());
            }
            else if (key is not null && line.Trim().Length > 0 && char.IsWhiteSpace(line[0]))
            {
                // A value folded onto the lines after its key.
                fields[key] = (fields[key] is { Length: > 0 } before && before is not (">" or "|" or ">-" or "|-") ? before + " " : string.Empty) + Unquote(line.Trim());
            }
        }

        return fields;
    }

    /// <summary>The instructions: the text after the front matter, or all of it when there is none.</summary>
    public static string Body(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var normalised = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!normalised.StartsWith("---\n", StringComparison.Ordinal))
        {
            return normalised;
        }

        var end = normalised.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (end < 0)
        {
            return normalised;
        }

        var after = normalised.IndexOf('\n', end + 4, StringComparison.Ordinal);
        return after < 0 ? string.Empty : normalised[(after + 1)..];
    }

    private static string Unquote(string value) =>
        value.Length >= 2 && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')) ? value[1..^1] : value;
}
