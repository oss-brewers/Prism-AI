using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Prism.Studio.Canvas.References;
using Prism.Studio.Canvas.Validation.Rules;

namespace Prism.Studio.Canvas.Validation;

/// <summary>A rule's words in one language.</summary>
/// <param name="Message">What is wrong, with <c>{{argument}}</c> placeholders.</param>
/// <param name="Fix">What to do.</param>
public sealed record RuleText(string Message, string Fix);

/// <summary>Every rule of passes 1 to 7 (T5.5, and pass 7 from T10.2; L03, section 3.1) with its code, pass, severity, kinds, whether the client implements it, and
/// its message and fix keys; the messages and fixes in the client's languages; and the client's <c>rules.generated.ts</c>, written from it.</summary>
public static class RuleCatalogue
{
    private static readonly Lazy<Dictionary<string, IReadOnlyDictionary<string, RuleText>>> Texts = new(LoadTexts);

    /// <summary>The rules, one instance each, in code order.</summary>
    public static IReadOnlyList<ICanvasRule> Rules { get; } =
    [
        new DocumentSchemaRule(), new SchemaVersionRule(), new NodeIdRule(), new SizeRule(), new VariableKeyRule(), new SecretEntryRule(), new SettingsRule(),
        new EdgeEndsRule(), new EdgePortRule(), new InputConnectedRule(), new RepeatableRule(), new BeginRule(), new ReachableRule(), new CycleRule(),
        new ContainerBodyRule(), new AnswersRule(), new HubRule(), new AttachmentRule(), new SingleAttachmentRule(), new TeamPatternRule(),
        new TeamReachRule(), new LaneRule(), new StageOrderRule(), new LastRouteRule(), new DatasetRule(), new RouteRuleRule(),
        new KnownTypeRule(), new CapabilityRule(), new ConfigSchemaRule(), new NodeCheckRule(), new ErrorPolicyRule(), new TypeVersionRule(),
        new NeverRunsRule(), new SomePathsRule(), new EnclosingRule(), new SelfRule(), new InsideOtherRule(), new OtherBranchRule(), new AbsentPathRule(),
        new SecretUseRule(), new ParseRule(), new DeclaredRule(), new ScopeProviderRule(),
        new DesignRefRule(), new DesignCycleRule(), new CatalogueRefRule(), new ItemVersionRule(), new ModelNamesRule(), new ToolCredentialRule(),
        new SkillScriptsRule(), new SecretExistsRule(), new PublishedRule(), new AgentTokensRule(), new AskInApiRule(),
        new ModelPolicyRule(), new ToolPolicyRule(), new McpPolicyRule(), new SandboxPolicyRule(), new LimitsPolicyRule(), new RequiredGuardrailRule(),
        new ContextPolicyRule(), new HostPolicyRule(),
        new TemplateFindingRule(), new EmbeddingModelRule(), new StrategyAvailableRule(),
    ];

    private static readonly FrozenDictionary<string, RuleInfo> ByCode = Rules.Select(r => r.Info).ToFrozenDictionary(i => i.Code, StringComparer.Ordinal);

    /// <summary>Every rule's entry, in code order.</summary>
    public static IReadOnlyList<RuleInfo> All { get; } = [.. Rules.Select(r => r.Info).OrderBy(i => i.Code, StringComparer.Ordinal)];

    /// <summary>The languages the messages are in: the client's.</summary>
    public static IReadOnlyList<string> Languages => [.. Texts.Value.Keys.Order(StringComparer.Ordinal)];

    /// <summary>A rule's entry, or null.</summary>
    public static RuleInfo? Find(string code) => ByCode.GetValueOrDefault(code);

    /// <summary>A rule's words in a language, or null.</summary>
    public static RuleText? Text(string code, string language = "en-GB") =>
        Texts.Value.TryGetValue(language, out var texts) ? texts.GetValueOrDefault(code) : null;

    /// <summary>A finding's message in a language, its arguments filled.</summary>
    public static string Render(Finding finding, string language = "en-GB")
    {
        ArgumentNullException.ThrowIfNull(finding);
        var text = Text(finding.Code, language)?.Message ?? finding.Code;
        foreach (var (key, value) in finding.Arguments)
        {
            text = text.Replace("{{" + key + "}}", value, StringComparison.Ordinal);
        }

        return text;
    }

    /// <summary>The client's <c>src/Web/src/canvas/validation/rules.generated.ts</c>: every rule's entry and the template filters, so that the
    /// two validators share one catalogue (L03, section 3.3).</summary>
    public static string TypeScript()
    {
        var builder = new StringBuilder();
        builder.Append("// Generated from Prism.Studio.Canvas's RuleCatalogue (L03, section 3.3). Do not edit: change the catalogue, then run the canvas tests with\n");
        builder.Append("// PRISM_STUDIO_UPDATE_RULES=1, which write this file; RuleCatalogueTests fail while it differs from the catalogue.\n\n");
        builder.Append("export interface GeneratedRule {\n  code: string;\n  pass: 1 | 2 | 3 | 4 | 5 | 6 | 7;\n  severity: 'error' | 'warning' | 'info';\n  clientSide: boolean;\n  kinds: readonly string[];\n  messageKey: string;\n  fixKey: string;\n}\n\n");
        builder.Append("export const generatedRules: readonly GeneratedRule[] = [\n");
        foreach (var rule in All)
        {
            var kinds = string.Join(", ", rule.Kinds.Select(k => $"'{CanvasSchema.Name(k)}'"));
            builder.Append(CultureInfo.InvariantCulture, $"  {{ code: '{rule.Code}', pass: {rule.Pass}, severity: '{rule.Severity.ToString().ToLowerInvariant()}', clientSide: {(rule.ClientSide ? "true" : "false")}, kinds: [{kinds}], messageKey: '{rule.MessageKey}', fixKey: '{rule.FixKey}' }},\n");
        }

        builder.Append("];\n\n/** The filters a template may use (L03, section 2.5): the moved list, which the server's parser and renderer allow. */\n");
        builder.Append("export const templateFilters: readonly string[] = [\n");
        foreach (var line in TemplateFilters.Allowed.Order(StringComparer.Ordinal).Chunk(8))
        {
            builder.Append("  ").Append(string.Join(", ", line.Select(f => $"'{f}'"))).Append(",\n");
        }

        builder.Append("];\n");
        return builder.ToString();
    }

    private static Dictionary<string, IReadOnlyDictionary<string, RuleText>> LoadTexts()
    {
        var assembly = typeof(RuleCatalogue).Assembly;
        var texts = new Dictionary<string, IReadOnlyDictionary<string, RuleText>>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Prism.Studio.Canvas.Messages.rules.", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var document = JsonDocument.Parse(stream);
            var language = document.RootElement.GetProperty("language").GetString()!;
            texts[language] = document.RootElement.GetProperty("rules").EnumerateObject().ToDictionary(
                p => p.Name,
                p => new RuleText(p.Value.GetProperty("message").GetString()!, p.Value.GetProperty("fix").GetString()!),
                StringComparer.Ordinal);
        }

        return texts;
    }
}
