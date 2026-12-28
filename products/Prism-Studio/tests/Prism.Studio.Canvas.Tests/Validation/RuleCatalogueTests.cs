using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Prism.Studio.Canvas.Validation;

namespace Prism.Studio.Canvas.Tests.Validation;

/// <summary>The rule catalogue (T5.5, pass 7 from T10.2): every code of L03, section 3.1, once; the client's <c>rules.generated.ts</c> written from it; every code with a
/// message and a fix in every language, equal to the client's own catalogue of texts.</summary>
public sealed partial class RuleCatalogueTests
{
    private static readonly string Generated = ValidatorParityTests.Source("src", "Web", "src", "canvas", "validation") + "/rules.generated.ts";

    [Fact]
    public void Every_code_of_l03_is_in_the_catalogue_once_with_its_pass()
    {
        string[] codes = [.. Range(101, 107), .. Range(201, 212), "CNV-220", "CNV-221", .. Range(230, 234), .. Range(301, 306), .. Range(401, 411), .. Range(501, 511), .. Range(601, 608), .. Range(701, 703)];

        RuleCatalogue.All.Select(r => r.Code).Should().Equal(codes);
        RuleCatalogue.All.Should().AllSatisfy(r => r.Pass.Should().Be(r.Code[4] - '0'));
        RuleCatalogue.All.Where(r => r.ClientSide).Should().AllSatisfy(r => r.Pass.Should().BeLessThanOrEqualTo(4));
        RuleCatalogue.Find("CNV-999").Should().BeNull();
        RuleCatalogue.Find("CNV-402")!.Severity.Should().Be(FindingSeverity.Warning);
        RuleCatalogue.Find("CNV-606")!.Severity.Should().Be(FindingSeverity.Info);
        RuleCatalogue.Find("CNV-210")!.Kinds.Should().Equal(CanvasKind.Agent);
        RuleCatalogue.Find("CNV-701")!.Kinds.Should().Equal(CanvasKind.Context);
        RuleCatalogue.Find("CNV-234")!.Kinds.Should().Equal(CanvasKind.Context);

        static IEnumerable<string> Range(int from, int to) => Enumerable.Range(from, to - from + 1).Select(n => $"CNV-{n}");
    }

    [Fact]
    public void The_clients_rules_generated_ts_is_written_from_the_catalogue()
    {
        var text = RuleCatalogue.TypeScript();
        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_UPDATE_RULES") == "1")
        {
            File.WriteAllText(Generated, text);
        }

        File.ReadAllText(Generated).ReplaceLineEndings("\n").Should().Be(text, "src/Web/src/canvas/validation/rules.generated.ts is written with PRISM_STUDIO_UPDATE_RULES=1");
        text.Should().Contain("code: 'CNV-101', pass: 1, severity: 'error', clientSide: true").And.Contain("'truncate'");
    }

    [Fact]
    public void Every_code_has_a_message_and_a_fix_in_every_language()
    {
        RuleCatalogue.Languages.Should().Equal("en-GB");
        foreach (var language in RuleCatalogue.Languages)
        {
            foreach (var rule in RuleCatalogue.All)
            {
                var text = RuleCatalogue.Text(rule.Code, language);
                text.Should().NotBeNull($"{rule.Code} has words in {language}");
                text!.Message.Should().NotBeNullOrWhiteSpace();
                text.Fix.Should().NotBeNullOrWhiteSpace();
            }
        }

        RuleCatalogue.Text("CNV-101", "fr-FR").Should().BeNull();
    }

    [Fact]
    public void The_clients_texts_are_the_catalogues()
    {
        var areas = JsonNode.Parse(File.ReadAllText(ValidatorParityTests.Source("src", "Web", "src", "i18n") + "/en-GB.areas.json"))!;

        foreach (var rule in RuleCatalogue.All)
        {
            var key = rule.MessageKey["rule.".Length..];
            areas["rule"]![key]!.GetValue<string>().Should().Be(RuleCatalogue.Text(rule.Code)!.Message, $"the client says what the server says for {rule.Code}");
            areas["fix"]![key]!.GetValue<string>().Should().Be(RuleCatalogue.Text(rule.Code)!.Fix);
        }
    }

    [Fact]
    public void A_finding_renders_with_its_arguments()
    {
        var finding = new Finding("CNV-410", FindingSeverity.Error, "m", "/nodes/1/config/text", "rule.cnv410") { Arguments = new Dictionary<string, string> { ["reference"] = "conv.x" } };

        RuleCatalogue.Render(finding).Should().Be("conv.x isn't declared.");
        RuleCatalogue.Render(finding with { Code = "CNV-000" }).Should().Be("CNV-000");
        foreach (var rule in RuleCatalogue.All)
        {
            Placeholder().Matches(RuleCatalogue.Text(rule.Code)!.Message).Select(m => m.Groups[1].Value)
                .Should().OnlyContain(name => name.Length > 0 && char.IsLower(name[0]), "a placeholder is an argument's name");
        }
    }

    [GeneratedRegex(@"\{\{(\w*)\}\}")]
    private static partial Regex Placeholder();
}
