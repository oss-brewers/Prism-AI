using Prism.Studio.Catalogue.Mcp;
using Prism.Studio.Catalogue.Prompts;
using Prism.Studio.Catalogue.Tools;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Catalogue.Reading;

/// <summary>The Catalogue module's part of the search of a workspace (L10, section 8): the tools, MCP servers, skills and prompts whose slug, name
/// or description matches the text. Each kind is what its own list route answers the caller (<see cref="ToolService.ListAsync"/>,
/// <see cref="McpServerService.ListAsync"/>, <see cref="Skills.SkillService.ListAsync"/>, <see cref="PromptService.ListAsync"/>), with its checks
/// and its sharing; a kind whose list refuses the caller is left out.</summary>
public sealed class CatalogueSearchSource(ToolService tools, McpServerService servers, Skills.SkillService skills, PromptService prompts) : IWorkspaceSearchSource
{
    /// <inheritdoc />
    public IReadOnlyList<string> Kinds { get; } = [SearchKinds.Tool, SearchKinds.McpServer, SearchKinds.Skill, SearchKinds.Prompt];

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SearchHit>> FindAsync(WorkspaceSearch search, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(search);
        var hits = new List<SearchHit>();
        if (search.Wants(SearchKinds.Tool) && await tools.ListAsync(ct) is { IsSuccess: true } listedTools)
        {
            hits.AddRange(listedTools.Value.Items.Where(t => search.Rank(t.Name, t.Slug, t.Description) is not null).Take(search.Limit)
                .Select(t => new SearchHit(SearchKinds.Tool, t.Id.ToString("D"), t.Name) { Slug = t.Slug, Description = Text(t.Description), Type = t.Source }));
        }

        if (search.Wants(SearchKinds.McpServer) && await servers.ListAsync(ct) is { IsSuccess: true } listedServers)
        {
            hits.AddRange(listedServers.Value.Items.Where(s => search.Rank(s.Name, s.Slug) is not null).Take(search.Limit)
                .Select(s => new SearchHit(SearchKinds.McpServer, s.Id.ToString("D"), s.Name) { Slug = s.Slug }));
        }

        if (search.Wants(SearchKinds.Skill) && await skills.ListAsync(ct) is { IsSuccess: true } listedSkills)
        {
            hits.AddRange(listedSkills.Value.Items.Where(s => search.Rank(s.Name, s.Slug, s.Description) is not null).Take(search.Limit)
                .Select(s => new SearchHit(SearchKinds.Skill, s.Id.ToString("D"), s.Name) { Slug = s.Slug, Description = Text(s.Description) }));
        }

        if (search.Wants(SearchKinds.Prompt) && await prompts.ListAsync(ct) is { IsSuccess: true } listedPrompts)
        {
            hits.AddRange(listedPrompts.Value.Where(p => search.Rank(p.Name, p.Slug, p.Description) is not null).Take(search.Limit)
                .Select(p => new SearchHit(SearchKinds.Prompt, p.Id.ToString("D"), p.Name) { Slug = p.Slug, Description = Text(p.Description) }));
        }

        return hits;
    }

    private static string? Text(string? description) => string.IsNullOrWhiteSpace(description) ? null : description;
}
