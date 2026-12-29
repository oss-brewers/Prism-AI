using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.SharedKernel;

namespace PrismRag.Plugins.Compilation;

/// <summary>The wiki prompts (design document 05, section 13.2).</summary>
public static class WikiPrompts
{
    /// <summary>The topics of a document's passages, each with its claims, as JSON.</summary>
    public const string Contribution = """
        Read the numbered passages below and list the concepts and entities they explain: for each, a short name, a one-sentence summary, and the claims the passages make about it, each with the number of the passage that makes it.
        {{ rules }}
        Answer with only a JSON object such as {"topics": [{"name": "Warranty", "summary": "What the warranty covers.", "claims": [{"statement": "The warranty lasts two years.", "passage": 1}]}]}.

        Passages:
        {{ passages }}
        """;

    /// <summary>Where new topics go in the wiki's page hierarchy, as JSON.</summary>
    public const string Blueprint = """
        A wiki has the pages below, each with its parent. Place each new topic on a page: an existing one when it belongs there, or a new page, with the title of its parent page if it has one. Keep the existing pages as they are.
        {{ rules }}
        Answer with only a JSON object such as {"pages": [{"title": "Warranty", "parent": "Contracts", "topics": ["Warranty period"]}]}.

        Pages:
        {{ pages }}

        New topics:
        {{ topics }}
        """;

    /// <summary>A page of the wiki from its claims, with citations and links, as plain text.</summary>
    public const string Page = """
        Write the wiki page "{{ title }}" from the numbered claims below, in the language of the claims. Cite each claim you use by its number in brackets, such as [2]. Link another page of the wiki where it helps by writing its title in double brackets, such as [[Contracts]]; the other pages are: {{ pages }}. Use only what the claims say.
        {{ rules }}
        Claims:
        {{ claims }}
        """;
}

/// <summary>A claim of a document's contribution to the wiki, with its chunk.</summary>
public sealed record WikiClaim(string Statement, string Source);

/// <summary>A topic of a document's contribution to the wiki.</summary>
public sealed record WikiTopic(string Name, string Summary, IReadOnlyList<WikiClaim> Claims);

/// <summary>What one document contributes to the wiki: its topics and their claims.</summary>
public sealed record WikiContribution(IReadOnlyList<WikiTopic> Topics);

/// <summary>A page the blueprint plans: its slug, title, parent and the topics it covers, by their normalised names.</summary>
public sealed record WikiPagePlan(string Slug, string Title, string? Parent, IReadOnlyList<string> Topics);

/// <summary>The wiki's planned pages.</summary>
public sealed record WikiBlueprint(IReadOnlyList<WikiPagePlan> Pages)
{
    /// <summary>A page's depth: 1 at the top.</summary>
    public int Depth(string slug)
    {
        var depth = 0;
        for (var page = Pages.FirstOrDefault(found => found.Slug == slug); page is not null && depth < 64; page = page.Parent is null ? null : Pages.FirstOrDefault(found => found.Slug == page.Parent))
        {
            depth++;
        }

        return depth;
    }
}

/// <summary>Step 1 of the wiki: the topics and claims of a document's chunks, cached by their content and the template.</summary>
public static class WikiContributionExtractor
{
    /// <summary>The contribution of a document's chunks.</summary>
    public static async Task<WikiContribution> ExtractAsync(CompilationContext context, IChatClient chat, IReadOnlyList<Chunk> chunks, int batch, string prompt, ICollection<StageWarning> warnings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        ArgumentNullException.ThrowIfNull(warnings);
        var topics = new List<WikiTopic>();
        foreach (var part in chunks.Chunk(batch))
        {
            var rendered = CompilerCalls.Render(prompt, context, new Dictionary<string, string>(StringComparer.Ordinal) { ["passages"] = CompilerCalls.Passages(part.Select(CompilerCalls.TextOf)) });
            var answer = await CompilerCalls.AskJsonAsync(context, chat, rendered, cancellationToken).ConfigureAwait(false);
            if (answer is not { } json || !json.TryGetProperty("topics", out var found) || found.ValueKind != JsonValueKind.Array)
            {
                warnings.Add(new StageWarning(CompilerCalls.MalformedWarning, "The model gave no topics for a group of passages."));
                continue;
            }

            foreach (var item in found.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object))
            {
                var name = Text(item, "name");
                if (name.Length == 0)
                {
                    continue;
                }

                var claims = item.TryGetProperty("claims", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Where(claim => claim.ValueKind == JsonValueKind.Object)
                        .Select(claim => (Statement: Text(claim, "statement"), Passage: claim.TryGetProperty("passage", out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var index) ? index : 0))
                        .Where(claim => claim.Statement.Length > 0 && claim.Passage >= 1 && claim.Passage <= part.Length)
                        .Select(claim => new WikiClaim(claim.Statement, part[claim.Passage - 1].Id))
                        .ToList()
                    : [];
                topics.Add(new WikiTopic(name, Text(item, "summary"), claims));
            }
        }

        // A topic named twice in the document is one.
        return new WikiContribution([.. topics.GroupBy(topic => EntityResolver.Normalise(topic.Name), StringComparer.Ordinal)
            .Select(group => new WikiTopic(group.First().Name, group.First().Summary, [.. group.SelectMany(topic => topic.Claims).Distinct()]))]);
    }

    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : string.Empty;
}

/// <summary>
/// Step 2 of the wiki: the page hierarchy. The pages planned before keep their slugs, titles and topics; the topics that
/// are on no page are placed by the model, on an existing page or a new one under a parent; a topic the model leaves out
/// gets a page of its own. A page's slug comes from its title, so it is the same at every run, and a page that would be
/// deeper than the limit goes under the deepest page the limit allows.
/// </summary>
public static class WikiBlueprintPlanner
{
    /// <summary>The slug of a page of a title: its words in lower case, joined by hyphens.</summary>
    public static string SlugOf(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        var slug = new StringBuilder();
        foreach (var character in EntityResolver.Normalise(title))
        {
            slug.Append(character == ' ' ? '-' : char.ToLowerInvariant(character));
        }

        return "wiki/" + (slug.Length == 0 ? "page" : slug.ToString());
    }

    /// <summary>The blueprint of the topics, from the one planned before.</summary>
    public static async Task<WikiBlueprint> PlanAsync(CompilationContext context, IChatClient chat, WikiBlueprint previous, IReadOnlyDictionary<string, string> topics, int maxDepth, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(topics);
        var pages = previous.Pages.Select(page => new Planned(page.Slug, page.Title, page.Parent, [.. page.Topics.Where(topics.ContainsKey)])).ToList();
        var placed = pages.SelectMany(page => page.Topics).ToHashSet(StringComparer.Ordinal);
        var fresh = topics.Where(topic => !placed.Contains(topic.Key)).OrderBy(topic => topic.Key, StringComparer.Ordinal).ToList();
        if (fresh.Count > 0)
        {
            var rendered = CompilerCalls.Render(WikiPrompts.Blueprint, context, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["pages"] = pages.Count == 0 ? "(none yet)" : string.Join('\n', pages.Select(page => $"- {page.Title}" + (page.Parent is { } parent && pages.Find(other => other.Slug == parent) is { } up ? $" (under {up.Title})" : string.Empty))),
                ["topics"] = string.Join('\n', fresh.Select(topic => "- " + topic.Value)),
            });
            var answer = await CompilerCalls.AskJsonAsync(context, chat, rendered, cancellationToken).ConfigureAwait(false);
            if (answer is { } json && json.TryGetProperty("pages", out var proposed) && proposed.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in proposed.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object))
                {
                    var title = item.TryGetProperty("title", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString()!.Trim() : string.Empty;
                    if (title.Length == 0)
                    {
                        continue;
                    }

                    var slug = SlugOf(title);
                    var parentTitle = item.TryGetProperty("parent", out var up) && up.ValueKind == JsonValueKind.String ? up.GetString()!.Trim() : null;
                    var page = pages.Find(found => found.Slug == slug);
                    if (page is null)
                    {
                        var parent = parentTitle is { Length: > 0 } && pages.Find(found => found.Slug == SlugOf(parentTitle)) is { } known && known.Slug != slug ? known.Slug : null;
                        page = new Planned(slug, title, parent, []);
                        pages.Add(page);
                    }

                    foreach (var topic in item.TryGetProperty("topics", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [])
                    {
                        var key = topic.ValueKind == JsonValueKind.String ? EntityResolver.Normalise(topic.GetString()!) : string.Empty;
                        if (topics.ContainsKey(key) && placed.Add(key))
                        {
                            page.Topics.Add(key);
                        }
                    }
                }
            }

            // A topic the model left out has a page of its own.
            foreach (var (key, name) in fresh.Where(topic => !placed.Contains(topic.Key)))
            {
                var slug = SlugOf(name);
                if (pages.Find(found => found.Slug == slug) is { } same)
                {
                    same.Topics.Add(key);
                }
                else
                {
                    pages.Add(new Planned(slug, name, null, [key]));
                }

                placed.Add(key);
            }
        }

        var blueprint = new WikiBlueprint([.. pages.Select(page => new WikiPagePlan(page.Slug, page.Title, page.Parent, page.Topics))]);

        // A page deeper than the limit goes under the deepest page the limit allows.
        var limited = blueprint.Pages.Select(page =>
        {
            var parent = page.Parent;
            while (parent is not null && blueprint.Depth(parent) >= maxDepth)
            {
                parent = blueprint.Pages.FirstOrDefault(found => found.Slug == parent)?.Parent;
            }

            return page with { Parent = parent };
        }).ToList();
        return new WikiBlueprint(limited);
    }

    private sealed record Planned(string Slug, string Title, string? Parent, List<string> Topics);
}

/// <summary>
/// Step 3 of the wiki: which pages must be written again. A page's contributions are the claims of its topics in every
/// document; it is dirty when their hash is not the one it was written from, or when it has not been written.
/// </summary>
public static class WikiDirtyTracker
{
    /// <summary>The hash of what a page is written from.</summary>
    public static string HashOf(WikiPagePlan page, IReadOnlyList<WikiTopic> topics)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(topics);
        var text = new StringBuilder(page.Title).Append('\u001e');
        foreach (var claim in topics.SelectMany(topic => topic.Claims).Select(claim => $"{claim.Source}\u001f{claim.Statement}").Order(StringComparer.Ordinal))
        {
            text.Append(claim).Append('\u001e');
        }

        return ContentHash.OfString(text.ToString()).ToHex();
    }

    /// <summary>The slugs of the pages to write again, of those whose contributions the hash function gives.</summary>
    public static IReadOnlySet<string> Dirty(IReadOnlyDictionary<string, string> hashes, IReadOnlyDictionary<string, CompiledArtifact> stored)
    {
        ArgumentNullException.ThrowIfNull(hashes);
        ArgumentNullException.ThrowIfNull(stored);
        return hashes.Where(page => !stored.TryGetValue(page.Key, out var written) || written.Fields.GetValueOrDefault("contributions") != page.Value)
            .Select(page => page.Key).ToHashSet(StringComparer.Ordinal);
    }
}

/// <summary>
/// Step 4 of the wiki: a page written from its claims, numbered for the model to cite; the citations kept as the chunks of
/// the claims it cites, and the links to other pages resolved, a link to a page that does not exist written as plain text.
/// </summary>
public static partial class WikiPageWriter
{
    /// <summary>The page, as an artifact.</summary>
    public static async Task<CompiledArtifact> WriteAsync(CompilationContext context, IChatClient chat, WikiPagePlan page, IReadOnlyList<WikiTopic> topics, WikiBlueprint blueprint, string hash, string prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(topics);
        ArgumentNullException.ThrowIfNull(blueprint);
        var claims = topics.SelectMany(topic => topic.Claims).Distinct().ToList();
        var others = blueprint.Pages.Where(other => other.Slug != page.Slug).ToList();
        var rendered = CompilerCalls.Render(prompt, context, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["title"] = page.Title,
            ["pages"] = others.Count == 0 ? "(none)" : string.Join(", ", others.Select(other => other.Title)),
            ["claims"] = string.Join('\n', claims.Select((claim, index) => string.Create(CultureInfo.InvariantCulture, $"[{index + 1}] {claim.Statement}"))),
        });
        var text = await CompilerCalls.AskTextAsync(context, chat, rendered, cancellationToken).ConfigureAwait(false);

        var cited = Citations().Matches(text).Select(match => int.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture)).Where(number => number >= 1 && number <= claims.Count).Distinct().Select(number => claims[number - 1].Source).ToList();
        var bySlug = others.ToDictionary(other => EntityResolver.Normalise(other.Title), other => other.Slug, StringComparer.Ordinal);
        var links = new List<string>();
        text = Links().Replace(text, match =>
        {
            var title = match.Groups["title"].Value.Trim();
            if (bySlug.TryGetValue(EntityResolver.Normalise(title), out var slug))
            {
                links.Add(slug);
                return match.Value;
            }

            return title;
        });
        var sources = cited.Count > 0 ? cited : [.. claims.Select(claim => claim.Source)];
        return new CompiledArtifact
        {
            Key = page.Slug,
            Title = page.Title,
            Body = text,
            SourceChunkIds = [.. sources.Distinct(StringComparer.Ordinal)],
            Fields = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["parent"] = page.Parent ?? string.Empty,
                ["links"] = string.Join(',', links.Distinct(StringComparer.Ordinal)),
                ["topics"] = string.Join("; ", topics.Select(topic => topic.Name)),
                ["contributions"] = hash,
            },
        };
    }

    [GeneratedRegex(@"\[(?<n>\d{1,4})\]")]
    private static partial Regex Citations();

    [GeneratedRegex(@"\[\[(?<title>[^\[\]]{1,200})\]\]")]
    private static partial Regex Links();
}

/// <summary>
/// The wiki of a dataset (design document 05, section 13.2; FR-KC-015), in five steps: (1) each changed document's topics
/// and claims, kept as its contribution; (2) the blueprint of pages, the pages planned before kept; (3) the pages whose
/// contributions changed marked dirty; (4) the dirty pages written again with citations and links, a page a person edited
/// left as it is unless a regeneration was asked for; (5) the pages left with no contributions removed. A page links the
/// pages it names, as edges.
/// </summary>
public sealed class WikiCompiler : IKnowledgeCompiler
{
    /// <summary>The prefix of the keys of the documents' contributions.</summary>
    public const string ContributionPrefix = "wiki-contribution/";

    /// <summary>The key of the blueprint.</summary>
    public const string BlueprintKey = "wiki-blueprint";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public CompilerDescriptor Descriptor { get; } = new()
    {
        Id = "compilation.wiki",
        DisplayName = "Wiki",
        ArtifactKind = "wiki",
        Scope = CompilationScope.Dataset,
        OptionsSchema = JsonSchemaDocument.Parse(string.Create(CultureInfo.InvariantCulture, $$$"""
            {"type":"object","properties":{
              "maxDepth":{"type":"integer","minimum":1,"maximum":6,"default":3,"title":"Deepest page level"},
              "batch":{"type":"integer","minimum":1,"maximum":100,"default":10,"title":"Chunks per call"},
              "prompt":{"type":"string","maxLength":{{{CompilerCalls.MaximumPromptLength}}},"description":"The page prompt, with {{ title }}, {{ claims }}, {{ pages }} and {{ rules }}"},
              "contributionPrompt":{"type":"string","maxLength":{{{CompilerCalls.MaximumPromptLength}}},"description":"The topic prompt, with {{ passages }} and {{ rules }}"},
              "globalRules":{"type":"string"}
            },"additionalProperties":false}
            """)),
    };

    /// <inheritdoc />
    public async Task<CompilationOutcome> CompileAsync(CompilationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var warnings = new List<StageWarning>();
        var chunks = await CompilerCalls.ChunksAsync(context, cancellationToken).ConfigureAwait(false);
        var byDocument = chunks.GroupBy(chunk => chunk.Fields.GetValueOrDefault("document_id")?.ToString() ?? "unknown", StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderBy(chunk => chunk.Ordinal).ToList(), StringComparer.Ordinal);
        var plan = context.Plan;
        var changed = plan is null ? byDocument.Keys.ToHashSet(StringComparer.Ordinal) : plan.Changed.Select(document => document.ToString()).ToHashSet(StringComparer.Ordinal);
        var removed = plan?.Removed.Select(document => document.ToString()).ToHashSet(StringComparer.Ordinal) ?? [];
        var regenerate = plan?.Regenerate ?? false;

        var stored = new Dictionary<string, CompiledArtifact>(StringComparer.Ordinal);
        await foreach (var artifact in context.ReadArtifactsAsync(cancellationToken).ConfigureAwait(false))
        {
            stored[artifact.Key] = artifact;
        }

        // Step 1: the contributions.
        var contributions = new SortedDictionary<string, WikiContribution>(StringComparer.Ordinal);
        foreach (var (key, artifact) in stored.Where(entry => entry.Key.StartsWith(ContributionPrefix, StringComparison.Ordinal)))
        {
            var document = key[ContributionPrefix.Length..];
            if (!changed.Contains(document) && !removed.Contains(document) && JsonSerializer.Deserialize<WikiContribution>(artifact.Body, _json) is { } contribution)
            {
                contributions[document] = contribution;
            }
        }

        var written = 0;
        IChatClient? chat = null;
        var toRead = byDocument.Where(entry => changed.Contains(entry.Key)).OrderBy(entry => entry.Key, StringComparer.Ordinal).ToList();
        if (toRead.Count > 0)
        {
            chat = CompilerCalls.Chat(context, "wiki");
            var batch = CompilerCalls.Number(context.Settings, "batch", 10, 1, 100);
            var prompt = CompilerCalls.Prompt(context.Settings, "contributionPrompt", WikiPrompts.Contribution);
            foreach (var (document, documentChunks) in toRead)
            {
                var contribution = await WikiContributionExtractor.ExtractAsync(context, chat, documentChunks, batch, prompt, warnings, cancellationToken).ConfigureAwait(false);
                contributions[document] = contribution;
                await context.WriteArtifactAsync(new CompiledArtifact
                {
                    Key = ContributionPrefix + document,
                    Title = "Wiki contribution of a document",
                    Body = JsonSerializer.Serialize(contribution, _json),
                    SourceChunkIds = [.. documentChunks.Select(chunk => chunk.Id)],
                    Fields = new Dictionary<string, string>(StringComparer.Ordinal) { ["document_id"] = document },
                }, cancellationToken).ConfigureAwait(false);
                written++;
            }
        }

        foreach (var document in removed)
        {
            await context.DeleteArtifactAsync(ContributionPrefix + document, cancellationToken).ConfigureAwait(false);
        }

        // Which document each cited chunk comes from, for the pages' source documents.
        var documentOf = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (document, contribution) in contributions)
        {
            foreach (var claim in contribution.Topics.SelectMany(topic => topic.Claims))
            {
                documentOf.TryAdd(claim.Source, document);
            }
        }

        // Step 2: the blueprint, from every contribution's topics.
        var topics = contributions.Values.SelectMany(contribution => contribution.Topics)
            .GroupBy(topic => EntityResolver.Normalise(topic.Name), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var previous = stored.TryGetValue(BlueprintKey, out var planned) && JsonSerializer.Deserialize<WikiBlueprint>(planned.Body, _json) is { } before ? before : new WikiBlueprint([]);
        var names = topics.ToDictionary(entry => entry.Key, entry => entry.Value[0].Name, StringComparer.Ordinal);
        var blueprint = topics.Count == 0 ? new WikiBlueprint([]) : await WikiBlueprintPlanner.PlanAsync(context, chat ??= CompilerCalls.Chat(context, "wiki"), previous, names, CompilerCalls.Number(context.Settings, "maxDepth", 3, 1, 6), cancellationToken).ConfigureAwait(false);

        // Step 5 first: a page with no topics left has no contributions, and goes with the pages no longer planned.
        var live = blueprint.Pages.Where(page => page.Topics.Count > 0).ToList();
        blueprint = new WikiBlueprint([.. live.Select(page => live.Any(other => other.Slug == page.Parent) ? page : page with { Parent = null })]);
        var slugs = blueprint.Pages.Select(page => page.Slug).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in stored.Keys.Where(key => key.StartsWith("wiki/", StringComparison.Ordinal) && !slugs.Contains(key)))
        {
            await context.DeleteArtifactAsync(gone, cancellationToken).ConfigureAwait(false);
        }

        // Step 3: the pages whose contributions changed.
        var pageTopics = blueprint.Pages.ToDictionary(page => page.Slug, page => (IReadOnlyList<WikiTopic>)[.. page.Topics.SelectMany(topic => topics[topic])], StringComparer.Ordinal);
        var hashes = blueprint.Pages.ToDictionary(page => page.Slug, page => WikiDirtyTracker.HashOf(page, pageTopics[page.Slug]), StringComparer.Ordinal);
        var dirty = regenerate ? hashes.Keys.ToHashSet(StringComparer.Ordinal) : WikiDirtyTracker.Dirty(hashes, stored);

        // Step 4: the dirty pages written again; a page a person edited is left unless a regeneration was asked for.
        var pages = new Dictionary<string, CompiledArtifact>(StringComparer.Ordinal);
        var prompt2 = CompilerCalls.Prompt(context.Settings, "prompt", WikiPrompts.Page);
        foreach (var page in blueprint.Pages)
        {
            if (dirty.Contains(page.Slug) && !(stored.TryGetValue(page.Slug, out var kept) && kept.Manual && !regenerate))
            {
                var artifact = await WikiPageWriter.WriteAsync(context, chat!, page, pageTopics[page.Slug], blueprint, hashes[page.Slug], prompt2, cancellationToken).ConfigureAwait(false);

                // The documents the page rests on, by its cited chunks, whose access decides who may read its record (C5.8).
                artifact = artifact with
                {
                    Fields = new Dictionary<string, string>(artifact.Fields, StringComparer.Ordinal)
                    {
                        [CompiledRecords.SourceDocuments] = string.Join(',', artifact.SourceChunkIds.Select(documentOf.GetValueOrDefault).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)),
                    },
                };
                await context.WriteArtifactAsync(artifact, cancellationToken).ConfigureAwait(false);
                pages[page.Slug] = artifact;
                written++;
            }
            else if (stored.TryGetValue(page.Slug, out var unchanged))
            {
                pages[page.Slug] = unchanged;
            }
        }

        await context.WriteArtifactAsync(new CompiledArtifact
        {
            Key = BlueprintKey,
            Title = "Wiki blueprint",
            Body = JsonSerializer.Serialize(blueprint, _json),
            SourceChunkIds = [.. contributions.Values.SelectMany(contribution => contribution.Topics).SelectMany(topic => topic.Claims).Select(claim => claim.Source).Distinct(StringComparer.Ordinal)],
            Fields = new Dictionary<string, string>(StringComparer.Ordinal) { ["pages"] = blueprint.Pages.Count.ToString(CultureInfo.InvariantCulture) },
        }, cancellationToken).ConfigureAwait(false);
        written++;

        // The links between the pages, every one of them, as the edges of the kind are replaced by those written.
        foreach (var (slug, page) in pages.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            foreach (var target in (page.Fields.GetValueOrDefault("links") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).Where(pages.ContainsKey))
            {
                await context.WriteEdgeAsync(new CompiledEdge { From = slug, To = target, Relation = "links_to", SourceChunkIds = page.SourceChunkIds }, cancellationToken).ConfigureAwait(false);
            }
        }

        return new CompilationOutcome(written, 0, warnings);
    }
}
