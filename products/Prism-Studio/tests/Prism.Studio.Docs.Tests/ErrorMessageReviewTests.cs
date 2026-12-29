using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Localization;

namespace Prism.Studio.Docs.Tests;

/// <summary>T12.6: every problem code says what happened and what to do next. Each code the product can answer with (the constants of its error
/// classes, and the codes the web client words) has a title, a detail pattern and a next step in every language of <see cref="ProblemTexts"/>, and a
/// sentence and a next step in every language of the web client; a problem carries its code's title; and every validation rule has a message and a
/// fix in every language.</summary>
public sealed partial class ErrorMessageReviewTests
{
    private static readonly string Web = Path.Combine(Docs.ProductRoot, "src", "Web", "src");

    /// <summary>Every problem code of the product: the <c>studio.*</c> constants of its error classes, the unexpected error's, and those the web
    /// client words (some are raised where they are written, as <c>studio.app.invalid</c>).</summary>
    internal static IReadOnlySet<string> KnownCodes()
    {
        var codes = new SortedSet<string>(StringComparer.Ordinal) { ProblemMapping.UnexpectedCode };
        foreach (var type in Docs.StudioAssemblies().SelectMany(Docs.TypesOf).Where(t => t is { IsAbstract: true, IsSealed: true } && ErrorClass().IsMatch(t.Name)))
        {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)))
            {
                if (field.GetRawConstantValue() is string code && code.StartsWith("studio.", StringComparison.Ordinal))
                {
                    codes.Add(code);
                }
            }
        }

        codes.UnionWith(RaisedInSource());
        codes.UnionWith(WebMessages().Keys);
        return codes;
    }

    /// <summary>The codes the compiled sources raise where they are written: <c>new Error("studio.…"</c>, a target-typed <c>new("studio.…"</c>, an
    /// operation's error, a fallback <c>?? "studio.…"</c>, and a constant of any class that one of those takes.</summary>
    private static IEnumerable<string> RaisedInSource()
    {
        var sources = new[] { "src", "hosts" }.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(Docs.ProductRoot, folder), "*.cs", SearchOption.AllDirectories))
            .Where(f => !Regex.IsMatch(f, @"[\\/](bin|obj|Received|Generated|node_modules)[\\/]"))
            .Select(File.ReadAllText).ToList();
        var all = string.Join('\n', sources);
        var raised = sources.SelectMany(s => RaisedLiteral().Matches(s).Select(m => m.Groups["code"].Value)).ToHashSet(StringComparer.Ordinal);
        foreach (var constant in sources.SelectMany(s => CodeConstant().Matches(s)))
        {
            if (Regex.IsMatch(all, @"(new Error\(|OperationError\(|StudioErrors\.Create\()\s*(\w+\.)?" + constant.Groups["name"].Value + @"\b"))
            {
                raised.Add(constant.Groups["code"].Value);
            }
        }

        return raised;
    }

    [Fact]
    public void Every_problem_code_has_a_title_a_detail_pattern_and_a_next_step_in_every_language()
    {
        var codes = KnownCodes();
        codes.Should().Contain(["studio.design.draft_changed", "studio.auth.sign_in_failed", "studio.attachment.too_large", "studio.internal"]);
        ProblemTexts.All.Languages.Should().Contain(PlatformLanguages.Source);
        var faults = new List<string>();
        foreach (var language in ProblemTexts.All.Languages)
        {
            var keys = ProblemTexts.All.KeysOf(language).ToHashSet(StringComparer.Ordinal);
            var culture = CultureInfo.GetCultureInfo(language);
            foreach (var code in codes)
            {
                foreach (var part in new[] { "title", "detail", "next" })
                {
                    if (!keys.Contains($"{code}.{part}"))
                    {
                        faults.Add($"{language}: {code} has no {part}");
                    }
                }

                if (keys.Contains($"{code}.next") && ProblemTexts.Next(code, culture) is { } next && (next.Length < 10 || !next.EndsWith('.')))
                {
                    faults.Add($"{language}: {code}'s next step is not a sentence: '{next}'");
                }

                if (keys.Contains($"{code}.title") && ProblemTexts.Title(code, culture) is { } title && !title.EndsWith('.'))
                {
                    faults.Add($"{language}: {code}'s title does not end with a full stop: '{title}'");
                }
            }
        }

        faults.Should().BeEmpty("a code says what happened (its title and detail) and what to do next, in Localization/problems.<language>.json");
    }

    [Fact]
    public void The_words_are_only_for_codes_that_exist()
    {
        ProblemTexts.Codes.Except(KnownCodes()).Should().BeEmpty("problems.en.json words no code the product does not have");
        foreach (var language in ProblemTexts.All.Languages)
        {
            ProblemTexts.All.KeysOf(language).Where(k => !KeyPattern().IsMatch(k)).Should().BeEmpty($"each key of problems.{language}.json is <code>.title, .detail or .next");
        }
    }

    [Fact]
    public void The_web_client_has_a_sentence_and_a_next_step_for_every_code_in_every_language()
    {
        var messages = WebMessages();
        var languages = Directory.EnumerateFiles(Path.Combine(Web, "i18n"), "*.json").Where(f => !f.EndsWith(".areas.json", StringComparison.Ordinal)).ToList();
        languages.Should().NotBeEmpty();
        var faults = new List<string>();
        foreach (var file in languages)
        {
            var language = Path.GetFileNameWithoutExtension(file);
            using var catalogue = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var code in KnownCodes())
            {
                if (!messages.TryGetValue(code, out var message))
                {
                    faults.Add($"{code} has no entry in src/Web/src/lib/problemMessages.ts");
                    continue;
                }

                if (Lookup(catalogue.RootElement, message.Text) is not { ValueKind: JsonValueKind.String } text || text.GetString()!.Length == 0)
                {
                    faults.Add($"{language}: {code}'s sentence {message.Text} is not in {Path.GetFileName(file)}");
                }

                if (message.Step.Length == 0)
                {
                    faults.Add($"{code} has no next step");
                }
            }
        }

        faults.Distinct().Should().BeEmpty();
    }

    [Fact]
    public void A_problem_carries_its_codes_title_and_a_components_code_its_kinds()
    {
        var problem = ProblemMapping.ToProblemDetails(StudioErrors.Create(StudioErrors.DesignDraftChanged, "Dana saved this design at 10:02."), "trace");
        problem.Title.Should().Be(ProblemTexts.Title(StudioErrors.DesignDraftChanged));
        problem.Detail.Should().Be("Dana saved this design at 10:02.");

        var passed = ProblemMapping.ToProblemDetails(new Error("model.context_length", "Too long.", ErrorKind.Unprocessable), "trace");
        passed.Title.Should().Be(ProblemMapping.TitleOf(ErrorKind.Unprocessable));

        var unexpected = ProblemMapping.ToProblemDetails(new Error("anything", "secret detail", ErrorKind.Unexpected), "trace");
        unexpected.Title.Should().Be(ProblemTexts.Title(ProblemMapping.UnexpectedCode));
        unexpected.Detail.Should().NotContain("secret");
    }

    [Fact]
    public void Every_validation_rule_has_a_message_and_a_fix_in_every_language()
    {
        RuleCatalogue.Languages.Should().NotBeEmpty();
        var faults = new List<string>();
        foreach (var language in RuleCatalogue.Languages)
        {
            foreach (var rule in RuleCatalogue.All)
            {
                var text = RuleCatalogue.Text(rule.Code, language);
                if (text is null || text.Message.Length == 0 || text.Fix.Length == 0)
                {
                    faults.Add($"{language}: {rule.Code} has no message or no fix");
                }
                else if (!text.Fix.EndsWith('.') || string.Equals(text.Fix, text.Message, StringComparison.Ordinal))
                {
                    faults.Add($"{language}: {rule.Code}'s fix does not say what to do: '{text.Fix}'");
                }
            }
        }

        faults.Should().BeEmpty();
    }

    /// <summary>The web client's map of codes to a sentence's key and a next step (<c>lib/problemMessages.ts</c>). The unexpected error's entry is
    /// keyed by the constant <c>internalCode</c> of <c>api/problems.ts</c>; the client's own <c>unreachableCode</c> is no code of the server's.</summary>
    private static Dictionary<string, (string Text, string Step)> WebMessages()
    {
        File.ReadAllText(Path.Combine(Web, "api", "problems.ts")).Should().Contain($"export const internalCode = '{ProblemMapping.UnexpectedCode}';");
        var text = File.ReadAllText(Path.Combine(Web, "lib", "problemMessages.ts")).Replace("[internalCode]", $"'{ProblemMapping.UnexpectedCode}'", StringComparison.Ordinal);
        return WebEntry().Matches(text).ToDictionary(m => m.Groups["code"].Value, m => (m.Groups["text"].Value, m.Groups["step"].Value), StringComparer.Ordinal);
    }

    private static JsonElement? Lookup(JsonElement root, string path)
    {
        var node = root;
        foreach (var part in path.Split('.'))
        {
            if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(part, out node))
            {
                return null;
            }
        }

        return node;
    }

    [GeneratedRegex(@"(?:new Error\(|new\(|OperationError\(|\?\?\s*)""(?<code>studio\.[a-z_.]+)""")]
    private static partial Regex RaisedLiteral();

    [GeneratedRegex(@"const string (?<name>\w+) = ""(?<code>studio\.[a-z_.]+)""")]
    private static partial Regex CodeConstant();

    [GeneratedRegex(@"(Errors|ErrorCodes|Codes)$")]
    private static partial Regex ErrorClass();

    [GeneratedRegex(@"'(?<code>studio\.[a-z_.]+)':\s*\{\s*text:\s*'(?<text>[^']+)',\s*step:\s*'(?<step>[^']*)'")]
    private static partial Regex WebEntry();

    [GeneratedRegex(@"^studio\.[a-z_]+(\.[a-z_]+)*\.(title|detail|next)$")]
    private static partial Regex KeyPattern();
}
