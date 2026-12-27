namespace PrismRag.Templates.Contracts;

/// <summary>The error codes of the skill routes (L10, section 7).</summary>
public static class SkillErrorCodes
{
    /// <summary>A folder without <c>SKILL.md</c>, a bad path, front matter that does not fit, or a limit exceeded.</summary>
    public const string Invalid = "skill.invalid";

    /// <summary>No skill, version or file of that name that the caller may read.</summary>
    public const string NotFound = "skill.not_found";
}

/// <summary>A skill as a list shows it (L10, section 3).</summary>
/// <param name="Name">Its name; a built-in skill's starts with <c>builtin/</c>.</param>
/// <param name="Description">Its description.</param>
/// <param name="LatestVersion">Its latest version, <c>sha256:…</c>.</param>
/// <param name="Label">The latest version's label, if it has one.</param>
/// <param name="HasScripts">Whether the latest version has scripts.</param>
/// <param name="Builtin">Whether it ships with Prism-RAG.</param>
public sealed record SkillSummaryResponse(string Name, string Description, string LatestVersion, string? Label, bool HasScripts, bool Builtin);

/// <summary>A file of a skill version.</summary>
/// <param name="Path">Its path in the skill.</param>
/// <param name="Role"><c>skill</c> for <c>SKILL.md</c>, <c>script</c> under <c>scripts/</c>, <c>resource</c> otherwise.</param>
/// <param name="SizeBytes">Its size.</param>
/// <param name="Tokens">Its tokens, for a text file.</param>
public sealed record SkillFileDto(string Path, string Role, long SizeBytes, int? Tokens);

/// <summary>A skill version: what putting it gave, or what reading it gives.</summary>
/// <param name="Name">The skill's name.</param>
/// <param name="Version">The version, <c>sha256:…</c>.</param>
/// <param name="Created">Whether putting it made a new version; false when the same files were there already.</param>
/// <param name="Label">Its label.</param>
/// <param name="FrontMatter">The front matter of its <c>SKILL.md</c>.</param>
/// <param name="InstructionsTokens">The tokens of its instructions.</param>
/// <param name="Files">Its files.</param>
public sealed record SkillVersionResponse(string Name, string Version, bool Created, string? Label, IReadOnlyDictionary<string, string> FrontMatter, int InstructionsTokens, IReadOnlyList<SkillFileDto> Files);

/// <summary>The list of skills.</summary>
/// <param name="Items">The skills.</param>
public sealed record SkillListResponse(IReadOnlyList<SkillSummaryResponse> Items);
