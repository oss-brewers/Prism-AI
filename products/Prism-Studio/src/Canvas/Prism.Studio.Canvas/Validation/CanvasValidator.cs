using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.Validation;

/// <summary>What a rule sees: the document as sent and, from pass 2, as read; the context; and where to add its findings.</summary>
public sealed class RuleContext
{
    private readonly List<Finding> _findings;

    internal RuleContext(JsonObject json, ValidationContext validation, List<Finding> findings)
    {
        Json = json;
        Validation = validation;
        _findings = findings;
    }

    /// <summary>The document as sent.</summary>
    public JsonObject Json { get; }

    /// <summary>The context.</summary>
    public ValidationContext Validation { get; }

    /// <summary>The document as read; from pass 2.</summary>
    /// <exception cref="InvalidOperationException">In pass 1, before the document is read.</exception>
    public CanvasDocument Document
    {
        get => field ?? throw new InvalidOperationException("Pass 1 reads the document as sent; the typed document exists from pass 2.");
        internal set
        {
            field = value;
            Tree = null;
            Sites = null;
        }
    }

    /// <summary>The document's kind.</summary>
    public CanvasKind Kind => Document.Kind;

    /// <summary>The document's nodes, located.</summary>
    [AllowNull]
    public DocumentTree Tree { get => field ??= new DocumentTree(Document, Validation.Nodes); private set; }

    /// <summary>Every reference of the document, with its verdict.</summary>
    [AllowNull]
    public IReadOnlyList<ReferenceSite> Sites { get => field ??= Reach.Analyse(Tree); private set; }

    /// <summary>The rule whose findings are being added.</summary>
    internal RuleInfo? Rule { get; set; }

    /// <summary>The severity the rule's findings take at this stage, when it differs from its own.</summary>
    internal FindingSeverity? StageSeverity { get; set; }

    /// <summary>The descriptor of a node's type in the document's kind, or null.</summary>
    public NodeDescriptor? DescriptorOf(CanvasNode node) => Validation.Nodes.Find(node.Type, Kind);

    /// <summary>Every graph of the document: its own, then each body, with the pointer prefix and the container that owns it.</summary>
    public IEnumerable<(CanvasGraph Graph, string Prefix, CanvasNode? Owner)> Graphs()
    {
        yield return (Document.Graph, string.Empty, null);
        foreach (var located in Tree.All.Where(l => l.Node.Body is not null))
        {
            yield return (located.Node.Body!, located.Pointer + "/body", located.Node);
        }
    }

    /// <summary>Adds a finding of the current rule.</summary>
    public void Add(string? nodeId, string pointer, params (string Key, string Value)[] arguments) => Add(null, nodeId, pointer, arguments);

    /// <summary>Adds a finding of the current rule with a severity of its own, as <c>CNV-302</c> has for what the workspace lacks.</summary>
    public void Add(FindingSeverity? severity, string? nodeId, string pointer, params (string Key, string Value)[] arguments)
    {
        var rule = Rule ?? throw new InvalidOperationException("A finding is added by a rule.");
        var informs = severity == FindingSeverity.Info || rule.Severity == FindingSeverity.Info;
        _findings.Add(new Finding(rule.Code, informs ? FindingSeverity.Info : StageSeverity ?? severity ?? rule.Severity, nodeId, pointer, rule.MessageKey)
        {
            Arguments = arguments.GroupBy(a => a.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.Ordinal),
            FixKey = rule.FixKey,
        });
    }
}

/// <summary>A rule's base: its catalogue entry, from the constructor.</summary>
public abstract class CanvasRule : ICanvasRule
{
    /// <summary>Creates the rule.</summary>
    protected CanvasRule(string code, int pass, FindingSeverity severity, bool clientSide, params CanvasKind[] kinds) =>
        Info = new RuleInfo(code, pass, severity, clientSide) { Kinds = kinds };

    /// <inheritdoc />
    public RuleInfo Info { get; }

    /// <inheritdoc />
    public abstract void Check(RuleContext context);
}

/// <summary>The validator (T5.5; L03, section 3): passes 1 to 6 over a document, and pass 7 over what Prism-RAG said of a context layer (T10.2). It never throws for a malformed document, its findings are in a
/// fixed order (pass, node id, pointer, code, compared ordinally), and it stops early: errors of pass 1 stop everything, errors of pass 2 stop
/// pass 4.</summary>
public sealed class CanvasValidator(IEnumerable<ICanvasRule>? rules = null)
{
    private readonly IReadOnlyList<ICanvasRule> _rules = [.. rules ?? RuleCatalogue.Rules];

    /// <summary>Validates a document as sent.</summary>
    public ValidationReport Validate(JsonNode? document, ValidationContext context, ValidationPasses passes = ValidationPasses.All)
    {
        ArgumentNullException.ThrowIfNull(context);
        var findings = new List<Finding>();
        if (document is not JsonObject json)
        {
            findings.Add(Unreadable(string.Empty));
            return new ValidationReport(findings);
        }

        var rule = new RuleContext(json, context, findings);
        try
        {
            if (passes.HasFlag(ValidationPasses.Document))
            {
                Run(rule, 1);
                if (ErrorsOf(findings, 1))
                {
                    return Report(findings, json);
                }
            }

            var reading = CanvasReader.ReadCurrent(json);
            if (!reading.IsReadable)
            {
                findings.Add(Unreadable(reading.Problem.Pointer));
                return Report(findings, json);
            }

            rule.Document = reading.Document;
            foreach (var (pass, flag) in new[] { (2, ValidationPasses.Structure), (3, ValidationPasses.Configuration), (4, ValidationPasses.References), (5, ValidationPasses.Solution), (6, ValidationPasses.Policy) })
            {
                if (passes.HasFlag(flag) && !(pass == 4 && ErrorsOf(findings, 2)))
                {
                    Run(rule, pass);
                }
            }

            // Pass 7 only with what Prism-RAG said, and never before a test run: a context layer under test is tried, not validated (L03, section 3.2).
            if (passes.HasFlag(ValidationPasses.Context) && context.Context is not null && context.Stage != PublicationStage.Test)
            {
                Run(rule, 7);
            }
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or InsufficientExecutionStackException))
        {
            // A rule that fails on a malformed document gives a finding, not an exception (L03, section 3).
            findings.Add(Unreadable(string.Empty));
        }

        return Report(findings, json);
    }

    /// <summary>Validates a document as read.</summary>
    public ValidationReport Validate(CanvasDocument document, ValidationContext context, ValidationPasses passes = ValidationPasses.All)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Validate(CanvasWriter.ToJson(document), context, passes);
    }

    private void Run(RuleContext context, int pass)
    {
        foreach (var rule in _rules.Where(r => r.Info.Pass == pass))
        {
            if (pass > 1 && rule.Info.Kinds.Count > 0 && !rule.Info.Kinds.Contains(context.Kind))
            {
                continue;
            }

            context.Rule = rule.Info;
            context.StageSeverity = pass switch
            {
                6 => PolicySeverity(context.Validation),
                7 when context.Validation.Stage == PublicationStage.Draft => FindingSeverity.Warning,
                _ => null,
            };
            rule.Check(context);
        }

        context.Rule = null;
        context.StageSeverity = null;
    }

    // Pass 6 by stage (L03, section 3.2): warnings in a draft, errors at publication, and errors before a test unless the policy says tests need
    // not obey it. A rule that informs (CNV-606) keeps its severity: the rule adds it with Info, which the stage does not raise.
    private static FindingSeverity PolicySeverity(ValidationContext context) => context.Stage switch
    {
        PublicationStage.Publish => FindingSeverity.Error,
        PublicationStage.Test when context.TestsObeyPolicy => FindingSeverity.Error,
        _ => FindingSeverity.Warning,
    };

    private static bool ErrorsOf(List<Finding> findings, int pass) =>
        findings.Any(f => f.Severity == FindingSeverity.Error && RuleCatalogue.Find(f.Code)?.Pass == pass);

    private static Finding Unreadable(string pointer)
    {
        var info = RuleCatalogue.Find("CNV-101")!;
        return new Finding(info.Code, FindingSeverity.Error, null, pointer, info.MessageKey) { FixKey = info.FixKey };
    }

    private static ValidationReport Report(List<Finding> findings, JsonObject json)
    {
        string? hash = null;
        try
        {
            hash = CanvasWriter.Hash(json);
        }
        catch (ArgumentException)
        {
            // A number that is not finite has no canonical form; such a document has no hash.
        }

        return new ValidationReport([.. findings.OrderBy(f => RuleCatalogue.Find(f.Code)?.Pass ?? 9)
            .ThenBy(f => f.NodeId ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(f => f.Pointer, StringComparer.Ordinal)
            .ThenBy(f => f.Code, StringComparer.Ordinal)])
        { DocumentHash = hash };
    }
}
