using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Studio.Canvas.Validation.Rules;

/// <summary>CNV-701: the templates a context layer compiles to pass Prism-RAG's validation. Each of Prism-RAG's findings lands on the node and the
/// pointer its template path came from, and on the document when it has no origin (T10.2).</summary>
internal sealed class TemplateFindingRule() : CanvasRule("CNV-701", 7, FindingSeverity.Error, false, CanvasKind.Context)
{
    public override void Check(RuleContext context)
    {
        var check = context.Validation.Context!;
        foreach (var finding in check.TemplateFindings)
        {
            var landed = ContextFindings.Land(finding.Pointer, check.Origins, context.Document);
            context.Add(
                finding.Severity == FindingSeverity.Error ? null : finding.Severity,
                landed.NodeId,
                landed.Pointer,
                ("code", finding.Code),
                ("template", finding.Arguments.GetValueOrDefault("template") ?? string.Empty),
                ("templatePointer", finding.Pointer),
                ("message", finding.Arguments.GetValueOrDefault("message") ?? finding.Code));
        }
    }
}

/// <summary>CNV-702: the datasets a retrieval strategy reads share one embedding model. A strategy reads the datasets its <c>datasets</c> names,
/// by node id or by dataset name, or every dataset of the layer when it names none; a dataset without an embedding model of its own is not
/// judged here (Prism-RAG's own validation knows an existing dataset's model).</summary>
internal sealed class EmbeddingModelRule() : CanvasRule("CNV-702", 7, FindingSeverity.Error, false, CanvasKind.Context)
{
    public override void Check(RuleContext context)
    {
        var document = context.Document;
        var datasets = document.Nodes.Where(n => n.Type == "dataset").ToList();
        foreach (var strategy in document.Nodes.Where(n => n.Type == "strategy"))
        {
            var named = strategy.Config.ValueKind == JsonValueKind.Object && strategy.Config.TryGetProperty("datasets", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToHashSet(StringComparer.Ordinal)
                : [];
            var read = named.Count == 0 ? datasets : datasets.Where(d => named.Contains(d.Id) || (Text(d.Config, "dataset") is { } name && named.Contains(name))).ToList();
            var models = new List<JsonElement>();
            foreach (var dataset in read)
            {
                if (dataset.Config.ValueKind == JsonValueKind.Object && dataset.Config.TryGetProperty("embedding", out var model) && model.ValueKind is JsonValueKind.String or JsonValueKind.Object
                    && !models.Any(m => JsonElement.DeepEquals(m, model)))
                {
                    models.Add(model);
                }
            }

            if (models.Count > 1)
            {
                var pointer = Structure.NodePointer(string.Empty, document.Graph, strategy.Id) + (named.Count == 0 ? string.Empty : "/config/datasets");
                context.Add(strategy.Id, pointer, ("models", string.Join(", ", models.Select(m => m.ValueKind == JsonValueKind.String ? m.GetString() : JsonNode.Parse(m.GetRawText())!.ToJsonString()))));
            }
        }
    }

    private static string? Text(JsonElement config, string name) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>CNV-703: a retrieval strategy is one the bound deployment has, and can run: <c>agentic</c> needs Prism-Agents registered there. A
/// strategy node without a choice takes its descriptor's default.</summary>
internal sealed class StrategyAvailableRule() : CanvasRule("CNV-703", 7, FindingSeverity.Error, false, CanvasKind.Context)
{
    public override void Check(RuleContext context)
    {
        if (context.Validation.Context!.Strategies is not { } strategies)
        {
            return;
        }

        var document = context.Document;
        foreach (var node in document.Nodes.Where(n => n.Type == "strategy"))
        {
            var chosen = node.Config.ValueKind == JsonValueKind.Object && node.Config.TryGetProperty("strategy", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : Default(context.DescriptorOf(node)?.ConfigSchema);
            if (string.IsNullOrEmpty(chosen))
            {
                continue;
            }

            var reason = !strategies.TryGetValue(chosen, out var unavailable) ? "the bound deployment does not have it" : unavailable;
            if (reason is not null)
            {
                context.Add(node.Id, Structure.NodePointer(string.Empty, document.Graph, node.Id) + "/config/strategy", ("strategy", chosen), ("reason", reason));
            }
        }
    }

    private static string? Default(JsonElement? schema) =>
        schema is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty("properties", out var properties) && properties.TryGetProperty("strategy", out var strategy)
        && strategy.TryGetProperty("default", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
