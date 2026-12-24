using System.Text.Json;
using System.Text.RegularExpressions;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Plugins.Chunking;

/// <summary>A rule set: ordered regular expressions for headings of levels 1 to 5, tried on the opening of a paragraph.</summary>
/// <param name="Name">The name of the set, as the settings name it.</param>
/// <param name="Levels">The expressions, the first for level 1; the first that matches gives the level.</param>
public sealed record HeadingRuleSet(string Name, IReadOnlyList<Regex> Levels)
{
    /// <summary>The level of a line, or null when no expression matches it.</summary>
    public int? LevelOf(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        for (var level = 0; level < Levels.Count; level++)
        {
            if (Levels[level].IsMatch(line))
            {
                return level + 1;
            }
        }

        return null;
    }
}

/// <summary>
/// The built-in rule sets (design document 05, section 8.2; FR-CHUNK-008): Markdown hashes; decimal numbering (1, 1.1,
/// 1.1.1 …); Roman numerals, then capital letters, then numbers; and the words of a document's structure, Part, Chapter,
/// Section and Article, in English, German, French, Spanish, Italian and Chinese.
/// </summary>
public static class HeadingRuleSets
{
    // A bound against an expression that backtracks without end, not a speed target: the lines are at most 200
    // characters, and a tenth of a second was exceeded on a machine under load by a line that matched at once.
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(1);

    /// <summary>Markdown headings: one to five hashes and a space.</summary>
    public static HeadingRuleSet Markdown { get; } = Set("markdown", @"^#\s+\S", @"^##\s+\S", @"^###\s+\S", @"^####\s+\S", @"^#####\s+\S");

    /// <summary>Decimal numbering: <c>1 Title</c>, <c>1.1 Title</c>, down to five numbers.</summary>
    public static HeadingRuleSet DecimalNumbering { get; } = Set(
        "decimal",
        @"^\d{1,3}\.?\s+\p{L}",
        @"^\d{1,3}\.\d{1,3}\.?\s+\p{L}",
        @"^\d{1,3}(\.\d{1,3}){2}\.?\s+\p{L}",
        @"^\d{1,3}(\.\d{1,3}){3}\.?\s+\p{L}",
        @"^\d{1,3}(\.\d{1,3}){4}\.?\s+\p{L}");

    /// <summary>Roman numerals, then capital letters, then numbers, then lower-case letters: <c>II.</c>, <c>B.</c>, <c>3.</c>, <c>c)</c>.</summary>
    public static HeadingRuleSet Roman { get; } = Set("roman", @"^[IVXLC]{1,6}\.\s+\p{L}", @"^[A-Z]\.\s+\p{L}", @"^\d{1,3}\.\s+\p{L}", @"^[a-z]\)\s+\p{L}");

    /// <summary>The words of a document's structure: Part, Chapter, Section, Article, in the supported languages.</summary>
    public static HeadingRuleSet Structure { get; } = Set(
        "structure",
        @"^(Part|PART|Teil|TEIL|Partie|PARTIE|Parte|PARTE)\s+[\dIVXLC]+\b|^第[一二三四五六七八九十百\d]+编",
        @"^(Chapter|CHAPTER|Kapitel|KAPITEL|Chapitre|CHAPITRE|Capítulo|CAPÍTULO|Capitolo|CAPITOLO)\s+[\dIVXLC]+\b|^第[一二三四五六七八九十百\d]+章",
        @"^(Section|SECTION|Abschnitt|ABSCHNITT|Sección|SECCIÓN|Sezione|SEZIONE|§)\s*[\dIVXLC]+\b|^第[一二三四五六七八九十百\d]+节",
        @"^(Article|ARTICLE|Art\.|Artikel|ARTIKEL|Artículo|ARTÍCULO|Articolo|ARTICOLO)\s*\d+\b|^第[一二三四五六七八九十百千\d]+条");

    /// <summary>The built-in sets by name.</summary>
    public static IReadOnlyDictionary<string, HeadingRuleSet> BuiltIn { get; } = new[] { Markdown, DecimalNumbering, Roman, Structure }.ToDictionary(set => set.Name, StringComparer.Ordinal);

    /// <summary>A set of the given expressions, checked; a user-defined set from the settings.</summary>
    /// <exception cref="PermanentPortException">An expression is not one, or there are none, or more than five.</exception>
    public static HeadingRuleSet Custom(string name, IReadOnlyList<string> expressions)
    {
        ArgumentNullException.ThrowIfNull(expressions);
        if (expressions.Count is 0 or > 5)
        {
            throw new PermanentPortException($"The heading rule set '{name}' has {expressions.Count} expressions; give one to five, the first for level 1.");
        }

        try
        {
            return Set(name, [.. expressions]);
        }
        catch (ArgumentException exception)
        {
            throw new PermanentPortException($"The heading rule set '{name}' has an expression that is not one: {exception.Message}", exception);
        }
    }

    private static HeadingRuleSet Set(string name, params string[] expressions) =>
        new(name, [.. expressions.Select(expression => new Regex(expression, RegexOptions.CultureInvariant, _timeout))]);
}

/// <summary>
/// Finds the headings of a document (design document 05, section 8.2, step 1): the parser's headings when it gave any and
/// no rule set is asked for; otherwise each rule set is tried on the opening line of every short paragraph, and the set
/// with the most matches is used, provided it has at least the minimum. A paragraph it matches becomes a heading of the
/// level it gives. Too few matches leave the document as it is.
/// </summary>
public static class HeadingDetector
{
    /// <summary>The longest paragraph that may be a heading, in characters.</summary>
    public const int MaximumHeadingLength = 200;

    /// <summary>The document with its headings, and the set that found them, or null when the parser's were used or none was found.</summary>
    public static (ParsedDocument Document, string? RuleSet) Detect(ParsedDocument document, IReadOnlyList<HeadingRuleSet> sets, int minimumMatches, bool forceRules)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(sets);
        if (!forceRules && document.Blocks.Any(block => block is HeadingBlock))
        {
            return (document, null);
        }

        var candidates = document.Blocks.OfType<ParagraphBlock>().Where(paragraph => paragraph.Text.Length <= MaximumHeadingLength).ToList();
        var best = sets
            .Select(set => (Set: set, Matches: candidates.Select(paragraph => (paragraph, Level: set.LevelOf(FirstLine(paragraph.Text)))).Where(match => match.Level is not null).ToList()))
            .OrderByDescending(result => result.Matches.Count)
            .FirstOrDefault();
        if (best.Set is null || best.Matches.Count < Math.Max(1, minimumMatches))
        {
            return (document, null);
        }

        var levels = best.Matches.ToDictionary(match => match.paragraph.Order, match => match.Level!.Value);
        var blocks = document.Blocks
            .Select(block => block is ParagraphBlock paragraph && levels.TryGetValue(paragraph.Order, out var level)
                ? new HeadingBlock(level, Clean(paragraph.Text, best.Set.Name)) { Order = paragraph.Order, Position = paragraph.Position, Language = paragraph.Language }
                : block)
            .ToList();
        return (document with { Blocks = blocks }, best.Set.Name);
    }

    /// <summary>The rule sets the settings ask for: the built-in ones named, then the user-defined ones.</summary>
    /// <exception cref="PermanentPortException">A built-in set is not known, or a user-defined one is not valid.</exception>
    public static IReadOnlyList<HeadingRuleSet> Sets(JsonElement? settings)
    {
        var sets = new List<HeadingRuleSet>();
        if (settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty("ruleSets", out var named) && named.ValueKind == JsonValueKind.Array)
        {
            foreach (var name in named.EnumerateArray().Select(element => element.GetString() ?? string.Empty))
            {
                sets.Add(HeadingRuleSets.BuiltIn.TryGetValue(name, out var set) ? set : throw new PermanentPortException($"There is no heading rule set '{name}'. The sets are: {string.Join(", ", HeadingRuleSets.BuiltIn.Keys)}."));
            }
        }
        else
        {
            sets.AddRange(HeadingRuleSets.BuiltIn.Values);
        }

        if (settings is { ValueKind: JsonValueKind.Object } custom && custom.TryGetProperty("customRuleSets", out var own) && own.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in own.EnumerateObject())
            {
                sets.Add(HeadingRuleSets.Custom(property.Name, [.. property.Value.EnumerateArray().Select(element => element.GetString() ?? string.Empty)]));
            }
        }

        return sets;
    }

    private static string FirstLine(string text) => text.Split('\n', 2)[0].Trim();

    // A Markdown heading loses its hashes; numbered headings keep their numbers, which readers cite.
    private static string Clean(string text, string set) => set == HeadingRuleSets.Markdown.Name ? text.TrimStart('#', ' ').Trim() : text.Trim();
}
