using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Functions;
using PrismRag.Abstractions.Models;
using PrismRag.Templates.Contracts;

namespace PrismRag.Templates.Application;

/// <summary>Reading the resolved document.</summary>
internal static partial class Doc
{
    public static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public static JsonObject? Object(JsonNode? node) => node as JsonObject;

    /// <summary>The member at a path of names, or null.</summary>
    public static JsonNode? At(JsonObject root, params string[] path)
    {
        JsonNode? node = root;
        foreach (var name in path)
        {
            node = node is JsonObject obj && obj.TryGetPropertyValue(name, out var next) ? next : null;
        }

        return node;
    }

    /// <summary>The objects of the list at a path, with their pointers.</summary>
    public static IEnumerable<(JsonObject Item, string Pointer)> Items(JsonObject root, params string[] path)
    {
        if (At(root, path) is not JsonArray list)
        {
            yield break;
        }

        var pointer = "/" + string.Join('/', path);
        for (var index = 0; index < list.Count; index++)
        {
            if (list[index] is JsonObject item)
            {
                yield return (item, $"{pointer}/{index}");
            }
        }
    }

    /// <summary>The strings of the list at a path, with their pointers.</summary>
    public static IEnumerable<(string Value, string Pointer, JsonArray List, int Index)> Strings(JsonObject root, params string[] path)
    {
        if (At(root, path) is not JsonArray list)
        {
            yield break;
        }

        var pointer = "/" + string.Join('/', path);
        for (var index = 0; index < list.Count; index++)
        {
            if (Text(list[index]) is { } value)
            {
                yield return (value, $"{pointer}/{index}", list, index);
            }
        }
    }

    /// <summary>A profile's <c>{{parameter}}</c>, which is written in when the profile is applied, not a reference yet.</summary>
    public static bool IsParameter(string text) => text.StartsWith("{{", StringComparison.Ordinal) && text.EndsWith("}}", StringComparison.Ordinal);

    /// <summary>A copy of an object without some members.</summary>
    public static JsonObject Without(JsonObject obj, params string[] members)
    {
        var copy = (JsonObject)obj.DeepClone();
        foreach (var member in members)
        {
            copy.Remove(member);
        }

        return copy;
    }

    public static JsonElement Element(JsonNode node) => JsonSerializer.SerializeToElement(node);

    /// <summary>The checker's faults, each as a pointer below <paramref name="prefix"/> and its message.</summary>
    public static IEnumerable<(string Pointer, string Message)> SchemaFaults(JsonElement schema, JsonNode value, string prefix)
    {
        foreach (var fault in JsonSchemaChecker.Check(schema, Element(value)))
        {
            var pointer = fault.Length > 1 && fault[0] == '\'' && fault.AsSpan(1).IndexOf('\'') + 1 is > 1 and var end ? fault[1..end] : string.Empty;
            yield return (prefix + pointer, fault);
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9._-]*@[1-9][0-9]*$", RegexOptions.CultureInvariant)]
    public static partial Regex FunctionReference();

    [GeneratedRegex(@"^[a-z0-9!#$&^_.+-]+/([a-z0-9!#$&^_.+-]+|\*)$", RegexOptions.CultureInvariant)]
    public static partial Regex MediaType();
}

/// <summary>The bounds of this deployment that budgets and limits must stay within (TPL-701, TPL-702).</summary>
internal static class TemplateBounds
{
    public const int Pages = 10_000;

    public const int Images = 5_000;

    public const long Tokens = 50_000_000;

    public const int Minutes = 240;

    public const int ExtractionRounds = 5;

    public const int ExtractionTools = 16;

    public const int ExtractionMaxOutputTokens = 32_000;

    public const int TimeoutSeconds = 600;

    public const int RetrievalModelCalls = 50;

    public const int RetrievalTokens = 500_000;

    /// <summary>The operators of the retrieval metadata filter, which a <c>match.metadata</c> condition uses; a test holds them equal.</summary>
    public static IReadOnlyList<string> MetadataOperators { get; } = ["=", "≠", "contains", "not contains", "starts with", "ends with", "in", "not in", ">", "≥", "<", "≤", "is empty", "is not empty"];
}

/// <summary>A plugin a template names, where, and the options it passes.</summary>
internal sealed record PluginUse(string Port, string Id, string Pointer, JsonObject Options, string OptionsPointer, string? Isolation, string? Scope);

/// <summary>The plugins of this deployment, by port, as their descriptors say.</summary>
internal sealed class PluginDescriptors(IEnumerable<IDocumentParser> parsers, IEnumerable<IChunker> chunkers, IEnumerable<IChunkEnricher> enrichers, IEnumerable<IKnowledgeCompiler> compilers)
{
    public const string Parser = "parser";

    public const string Chunker = "chunker";

    public const string Enricher = "enricher";

    public const string Compiler = "compiler";

    public IReadOnlyList<ParserDescriptor> Parsers { get; } = [.. parsers.Select(parser => parser.Descriptor)];

    public IReadOnlyList<ChunkerDescriptor> Chunkers { get; } = [.. chunkers.Select(chunker => chunker.Descriptor)];

    public IReadOnlyList<EnricherDescriptor> Enrichers { get; } = [.. enrichers.Select(enricher => enricher.Descriptor)];

    public IReadOnlyList<CompilerDescriptor> Compilers { get; } = [.. compilers.Select(compiler => compiler.Descriptor)];

    public JsonSchemaDocument? SchemaOf(string port, string id) => port switch
    {
        Parser => Parsers.FirstOrDefault(d => d.Id == id)?.OptionsSchema,
        Chunker => Chunkers.FirstOrDefault(d => d.Id == id)?.OptionsSchema,
        Enricher => Enrichers.FirstOrDefault(d => d.Id == id)?.OptionsSchema,
        Compiler => Compilers.FirstOrDefault(d => d.Id == id)?.OptionsSchema,
        _ => null,
    };

    public bool IsLoaded(string port, string id) => SchemaOf(port, id) is not null;

    /// <summary>The plugins a resolved template names (pass 3).</summary>
    public static IEnumerable<PluginUse> Uses(TemplateKind kind, JsonObject resolved)
    {
        if (kind == TemplateKind.Ingestion)
        {
            if (Doc.Object(Doc.At(resolved, "stages", "parse")) is { } parse && Doc.Text(parse["parser"]) is { } parser && parser != "auto")
            {
                yield return new PluginUse(Parser, parser, "/stages/parse/parser", Doc.Without(parse, "parser", "isolation"), "/stages/parse", Doc.Text(parse["isolation"]), null);
            }

            if (Doc.Object(Doc.At(resolved, "stages", "chunk")) is { } chunk && Doc.Text(chunk["chunker"]) is { } chunker)
            {
                yield return new PluginUse(Chunker, chunker, "/stages/chunk/chunker", Doc.Without(chunk, "chunker", "apply"), "/stages/chunk", null, null);
            }

            foreach (var (item, pointer) in Doc.Items(resolved, "stages", "enrich"))
            {
                if (Doc.Text(item["enricher"]) is { } enricher)
                {
                    yield return new PluginUse(Enricher, enricher, pointer + "/enricher", Doc.Without(item, "enricher", "skill", "required", "model"), pointer, null, null);
                }
            }
        }
        else if (kind == TemplateKind.Compilation)
        {
            foreach (var (item, pointer) in Doc.Items(resolved, "compilers"))
            {
                if (Doc.Text(item["compiler"]) is { } compiler)
                {
                    yield return new PluginUse(Compiler, compiler, pointer + "/compiler", Doc.Without(item, "compiler", "scope", "extraction", "claims", "ontology", "entityTypes"), pointer, null, Doc.Text(item["scope"]));
                }
            }
        }
    }
}

/// <summary>TPL-301: each plugin named is loaded in this deployment.</summary>
internal sealed class PluginLoadedRule(PluginDescriptors plugins) : ITemplateRule
{
    public string Code => "TPL-301";

    public int Pass => 3;

    public bool AppliesTo(TemplateKind kind) => kind is TemplateKind.Ingestion or TemplateKind.Compilation;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        foreach (var use in PluginDescriptors.Uses(context.Kind, context.Resolved))
        {
            if (plugins.IsLoaded(use.Port, use.Id))
            {
                context.Pin("plugins", $"{use.Port}:{use.Id}");
            }
            else
            {
                context.Error(Code, use.Pointer, $"No {use.Port} '{use.Id}' is loaded in this deployment.", "Name one that GET /catalog lists, or enable its plugin.");
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>TPL-302: a stage's options match the schema its plugin's descriptor declares.</summary>
internal sealed class PluginOptionsRule(PluginDescriptors plugins) : ITemplateRule
{
    public string Code => "TPL-302";

    public int Pass => 3;

    public bool AppliesTo(TemplateKind kind) => kind is TemplateKind.Ingestion or TemplateKind.Compilation;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        foreach (var use in PluginDescriptors.Uses(context.Kind, context.Resolved))
        {
            if (plugins.SchemaOf(use.Port, use.Id) is { } schema)
            {
                foreach (var (pointer, message) in Doc.SchemaFaults(schema.Root, use.Options, use.OptionsPointer))
                {
                    context.Error(Code, pointer, $"The options of {use.Port} '{use.Id}': {message}");
                }
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>TPL-303: a parser supports the isolation asked for; a compiler runs at the scope asked for.</summary>
internal sealed class PluginCapabilitiesRule(PluginDescriptors plugins) : ITemplateRule
{
    public string Code => "TPL-303";

    public int Pass => 3;

    public bool AppliesTo(TemplateKind kind) => kind is TemplateKind.Ingestion or TemplateKind.Compilation;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        foreach (var use in PluginDescriptors.Uses(context.Kind, context.Resolved))
        {
            if (use.Port == PluginDescriptors.Parser && use.Isolation is { } isolation && plugins.Parsers.FirstOrDefault(d => d.Id == use.Id) is { } parser)
            {
                var asked = isolation switch { "in-process" => IsolationMode.InProcess, "parser-host" => IsolationMode.ParserHost, _ => (IsolationMode?)null };
                if (asked is null)
                {
                    context.Error(Code, use.OptionsPointer + "/isolation", "Isolation is 'in-process' or 'parser-host'.");
                }
                else if (asked == IsolationMode.InProcess && parser.Isolation == IsolationMode.ParserHost)
                {
                    context.Error(Code, use.OptionsPointer + "/isolation", $"The parser '{use.Id}' runs only in the parser host, never in process.", "Remove \"isolation\", or set it to 'parser-host'.");
                }
            }

            if (use.Port == PluginDescriptors.Compiler && use.Scope is { } scope && plugins.Compilers.FirstOrDefault(d => d.Id == use.Id) is { } compiler)
            {
                var wanted = compiler.Scope == CompilationScope.Dataset ? "dataset" : "document";
                if (scope != wanted)
                {
                    context.Error(Code, use.OptionsPointer + "/scope", $"The compiler '{use.Id}' runs at the {wanted} scope, not '{scope}'.", $"Set \"scope\" to '{wanted}', or remove it.");
                }
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>TPL-304: a strategy named is registered, and its section matches its schema.</summary>
internal sealed class StrategyRegisteredRule(IStrategyCatalogue strategies) : ITemplateRule
{
    public string Code => "TPL-304";

    public int Pass => 3;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Retrieval;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        if (Doc.Text(context.Resolved["strategy"]) is not { } id || Doc.IsParameter(id))
        {
            return ValueTask.CompletedTask;
        }

        if (strategies.Strategies.FirstOrDefault(strategy => strategy.Id == id) is not { } strategy)
        {
            context.Error(Code, "/strategy", $"No strategy '{id}' is registered: {string.Join(", ", strategies.Strategies.Select(s => s.Id))}.");
        }
        else if (context.Resolved[id] is JsonObject section)
        {
            foreach (var (pointer, message) in Doc.SchemaFaults(strategy.SectionSchema, section, "/" + id))
            {
                context.Error(Code, pointer, $"The section of the strategy '{id}': {message}");
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>A template reference a resolved template makes, and how to write its pinned form back.</summary>
internal sealed record TemplateReferenceUse(TemplateKind Target, string Pointer, string Value, Action<string> Write);

/// <summary>TPL-401: each template reference resolves, is of the kind its place needs, and is published; at publication it is pinned.</summary>
internal sealed class TemplateReferencesRule(ITemplateResolver resolver) : ITemplateRule
{
    public string Code => "TPL-401";

    public int Pass => 4;

    public bool AppliesTo(TemplateKind kind) => kind is not TemplateKind.Retrieval;

    /// <summary>The template references of a resolved document, by kind of template.</summary>
    public static IEnumerable<TemplateReferenceUse> Uses(TemplateKind kind, JsonObject resolved)
    {
        IEnumerable<TemplateReferenceUse> One(JsonObject parent, string member, string pointer, TemplateKind target) =>
            Doc.Text(parent[member]) is { } value && !Doc.IsParameter(value) ? [new(target, pointer, value, pinned => parent[member] = pinned)] : [];

        IEnumerable<TemplateReferenceUse> List(JsonObject root, TemplateKind target, params string[] path) =>
            Doc.Strings(root, path).Where(entry => !Doc.IsParameter(entry.Value))
                .Select(entry => new TemplateReferenceUse(target, entry.Pointer, entry.Value, pinned => entry.List[entry.Index] = pinned)).ToList();

        switch (kind)
        {
            case TemplateKind.Ingestion:
                foreach (var use in List(resolved, TemplateKind.Extraction, "stages", "extract"))
                {
                    yield return use;
                }

                if (Doc.Object(Doc.At(resolved, "stages")) is { } stages)
                {
                    foreach (var use in One(stages, "compile", "/stages/compile", TemplateKind.Compilation))
                    {
                        yield return use;
                    }
                }

                break;
            case TemplateKind.Extraction:
                foreach (var use in One(resolved, "ontology", "/ontology", TemplateKind.Ontology))
                {
                    yield return use;
                }

                break;
            case TemplateKind.Compilation:
                foreach (var (item, pointer) in Doc.Items(resolved, "compilers"))
                {
                    foreach (var use in One(item, "extraction", pointer + "/extraction", TemplateKind.Extraction)
                        .Concat(One(item, "claims", pointer + "/claims", TemplateKind.Extraction))
                        .Concat(One(item, "ontology", pointer + "/ontology", TemplateKind.Ontology)))
                    {
                        yield return use;
                    }
                }

                break;
            case TemplateKind.Profile:
                foreach (var use in List(resolved, TemplateKind.Ingestion, "ingestion")
                    .Concat(List(resolved, TemplateKind.Extraction, "extraction"))
                    .Concat(One(resolved, "ontology", "/ontology", TemplateKind.Ontology))
                    .Concat(One(resolved, "compilation", "/compilation", TemplateKind.Compilation))
                    .Concat(One(resolved, "retrieval", "/retrieval", TemplateKind.Retrieval)))
                {
                    yield return use;
                }

                break;
        }
    }

    public async ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        foreach (var use in Uses(context.Kind, context.Resolved).ToList())
        {
            if (!TemplateReference.TryParse(use.Value, out var reference))
            {
                context.Error(Code, use.Pointer, $"'{use.Value}' is not a template reference.", "Write name, name@3, name@sha256:<hash> or builtin/name@1.");
                continue;
            }

            var resolved = await resolver.ResolveAsync(use.Target, use.Value, context.IsPublish, cancellationToken).ConfigureAwait(false);
            if (resolved.IsFailure)
            {
                var retired = resolved.Error.Code == TemplateErrorCodes.Retired;
                var message = retired ? $"'{use.Value}' is retired and cannot be referenced anew." : $"'{use.Value}' names no published {use.Target.ToWire()} template that you can read.";
                if (retired)
                {
                    context.Error(Code, use.Pointer, message);
                }
                else
                {
                    context.ErrorWhenPublishing(Code, use.Pointer, message, "Publish it first, or name another.");
                }

                continue;
            }

            var pinned = reference.PinnedTo(resolved.Value.Identity).ToString();
            context.Pin("templates", pinned);
            if (context.IsPublish)
            {
                use.Write(pinned);
            }
        }
    }
}

/// <summary>TPL-404: no template names itself, directly or through the template it names.</summary>
internal sealed class NoCycleRule(ITemplateResolver resolver) : ITemplateRule
{
    public string Code => "TPL-404";

    public int Pass => 4;

    public bool AppliesTo(TemplateKind kind) => kind is TemplateKind.Ingestion or TemplateKind.Compilation or TemplateKind.Profile;

    public async ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.Name is not { } own)
        {
            return;
        }

        foreach (var use in TemplateReferencesRule.Uses(context.Kind, context.Resolved).ToList())
        {
            if (!TemplateReference.TryParse(use.Value, out var reference))
            {
                continue;
            }

            if (use.Target == context.Kind && reference.Name == own && !reference.IsBuiltIn)
            {
                context.Error(Code, use.Pointer, "A template cannot name itself.");
                continue;
            }

            // One step further: a compilation's extraction, or an ingestion's compilation, must not name this template back.
            var named = await resolver.ResolveAsync(use.Target, use.Value, forNewPin: false, cancellationToken).ConfigureAwait(false);
            if (named.IsSuccess && JsonNode.Parse(named.Value.Document.GetRawText()) is JsonObject document
                && TemplateReferencesRule.Uses(use.Target, document).Any(back => back.Target == context.Kind && TemplateReference.TryParse(back.Value, out var backReference) && backReference.Name == own && !backReference.IsBuiltIn))
            {
                context.Error(Code, use.Pointer, $"'{use.Value}' names this template back: references must not form a cycle.");
            }
        }
    }
}

/// <summary>A skill a template names.</summary>
internal sealed record SkillUse(string Pointer, string Value, Action<string> Write);

/// <summary>TPL-402: each skill reference resolves; at publication it is pinned to the skill's version.</summary>
internal sealed class SkillReferencesRule(ISkillLibrary skills) : ITemplateRule
{
    public string Code => "TPL-402";

    public int Pass => 4;

    public bool AppliesTo(TemplateKind kind) => kind is TemplateKind.Extraction or TemplateKind.Ingestion;

    public static IEnumerable<SkillUse> Uses(TemplateKind kind, JsonObject resolved)
    {
        if (kind == TemplateKind.Extraction && Doc.Text(resolved["skill"]) is { } skill && !Doc.IsParameter(skill))
        {
            yield return new SkillUse("/skill", skill, pinned => resolved["skill"] = pinned);
        }

        if (kind == TemplateKind.Ingestion)
        {
            foreach (var (item, pointer) in Doc.Items(resolved, "stages", "enrich"))
            {
                if (Doc.Text(item["skill"]) is { } value && !Doc.IsParameter(value))
                {
                    yield return new SkillUse(pointer + "/skill", value, pinned => item["skill"] = pinned);
                }
            }
        }
    }

    public async ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        foreach (var use in Uses(context.Kind, context.Resolved).ToList())
        {
            var skill = await skills.FindAsync(use.Value, cancellationToken).ConfigureAwait(false);
            if (skill is null)
            {
                context.ErrorWhenPublishing(Code, use.Pointer, $"'{use.Value}' names no skill that you can read.", "Upload the skill, or name another.");
                continue;
            }

            var pinned = $"{skill.Name}@sha256:{skill.Version}";
            context.Pin("skills", pinned);
            if (context.IsPublish)
            {
                use.Write(pinned);
            }
        }
    }
}

/// <summary>TPL-405: a skill with scripts needs the host's script runner.</summary>
internal sealed class SkillScriptsRule(ISkillLibrary skills, HostCapabilities host) : ITemplateRule
{
    public string Code => "TPL-405";

    public int Pass => 4;

    public bool AppliesTo(TemplateKind kind) => kind is TemplateKind.Extraction or TemplateKind.Ingestion;

    public async ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        if (host.SkillScripts)
        {
            return;
        }

        foreach (var use in SkillReferencesRule.Uses(context.Kind, context.Resolved).ToList())
        {
            if (await skills.FindAsync(use.Value, cancellationToken).ConfigureAwait(false) is { HasScripts: true })
            {
                context.Error(Code, use.Pointer, $"The skill '{use.Value}' has scripts, and this host supplies no skill script runner.", "Name a skill without scripts, or run it on a host that supplies ISkillScriptRunner.");
            }
        }
    }
}

/// <summary>A supporting function a template names, and the field it maps when it maps one.</summary>
internal sealed record FunctionUse(string Pointer, string Value, string? Field, bool AsTool);

/// <summary>TPL-403: each function reference names a version and resolves.</summary>
internal sealed class FunctionReferencesRule(IFunctionCatalogue functions) : ITemplateRule
{
    public string Code => "TPL-403";

    public int Pass => 4;

    public bool AppliesTo(TemplateKind kind) => kind is TemplateKind.Extraction or TemplateKind.Retrieval or TemplateKind.Ontology;

    public static IEnumerable<FunctionUse> Uses(TemplateKind kind, JsonObject resolved)
    {
        switch (kind)
        {
            case TemplateKind.Extraction:
                if (resolved["map"] is JsonObject map)
                {
                    foreach (var (field, value) in map)
                    {
                        var pointer = "/map/" + field.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
                        if (Doc.Text(value) is { } single)
                        {
                            yield return new FunctionUse(pointer, single, field, false);
                        }
                        else if (value is JsonArray list)
                        {
                            for (var index = 0; index < list.Count; index++)
                            {
                                if (Doc.Text(list[index]) is { } entry)
                                {
                                    yield return new FunctionUse($"{pointer}/{index}", entry, field, false);
                                }
                            }
                        }
                    }
                }

                foreach (var (value, pointer, _, _) in Doc.Strings(resolved, "tools"))
                {
                    yield return new FunctionUse(pointer, value, null, true);
                }

                foreach (var (value, pointer, _, _) in Doc.Strings(resolved, "validate"))
                {
                    yield return new FunctionUse(pointer, value, null, false);
                }

                break;
            case TemplateKind.Retrieval:
                foreach (var (value, pointer, _, _) in Doc.Strings(resolved, "postprocess"))
                {
                    yield return new FunctionUse(pointer, value, null, false);
                }

                break;
            case TemplateKind.Ontology:
                foreach (var (type, typePointer) in Doc.Items(resolved, "entityTypes"))
                {
                    foreach (var (attribute, pointer) in Doc.Items(type, "attributes"))
                    {
                        if (Doc.Text(attribute["normalise"]) is { } normalise)
                        {
                            yield return new FunctionUse($"{typePointer}{pointer}/normalise", normalise, null, false);
                        }
                    }
                }

                break;
        }
    }

    public static (string Id, int Version)? Parse(string value)
    {
        if (!Doc.FunctionReference().IsMatch(value))
        {
            return null;
        }

        var at = value.AsSpan().LastIndexOf('@');
        return (value[..at], int.Parse(value.AsSpan(at + 1), System.Globalization.CultureInfo.InvariantCulture));
    }

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        foreach (var use in Uses(context.Kind, context.Resolved))
        {
            if (Parse(use.Value) is not { } reference)
            {
                context.Error(Code, use.Pointer, $"'{use.Value}' is not a function reference with a version: a function is named as id@version.", "Add the version, such as dates.normalise@1.");
            }
            else if (functions.Find(reference.Id, reference.Version) is null)
            {
                context.Error(Code, use.Pointer, $"No function '{use.Value}' is in this deployment's catalogue.", "Name one that GET /catalog/capabilities lists.");
            }
            else
            {
                context.Pin("functions", use.Value);
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>TPL-406: a function's input accepts the field it maps; one under <c>tools</c> can be called by a model.</summary>
internal sealed class FunctionSchemasRule(IFunctionCatalogue functions) : ITemplateRule
{
    public string Code => "TPL-406";

    public int Pass => 4;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Extraction;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        foreach (var use in FunctionReferencesRule.Uses(context.Kind, context.Resolved))
        {
            if (FunctionReferencesRule.Parse(use.Value) is not { } reference || functions.Find(reference.Id, reference.Version) is not { } function)
            {
                continue;
            }

            if (use.AsTool && !function.Descriptor.Callable)
            {
                context.Error(Code, use.Pointer, $"The function '{use.Value}' cannot be called by a model: its input schema is not one a model can fill.");
            }

            if (use.Field is { } field && OutputSchemaRules.FieldSchema(context.Resolved, field) is JsonObject fieldSchema
                && Doc.Text(fieldSchema["type"]) is { } fieldType
                && function.Descriptor.InputSchema.Root.ValueKind == JsonValueKind.Object && function.Descriptor.InputSchema.Root.TryGetProperty("type", out var input) && input.ValueKind == JsonValueKind.String)
            {
                var accepted = input.GetString()!;
                var fits = accepted == fieldType || (accepted == "number" && fieldType == "integer");
                if (!fits)
                {
                    context.Error(Code, use.Pointer, $"The function '{use.Value}' takes a {accepted}, and the field '{field}' is a {fieldType}.");
                }
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>A model target a template names, the kind of model, and what the use needs of it.</summary>
internal sealed record ModelPlace(string Pointer, string Target, ModelKind Kind, ModelCapabilities Needs);

/// <summary>The model targets of a resolved template (pass 5).</summary>
internal static class ModelPlaces
{
    public static IEnumerable<ModelPlace> Of(TemplateKind kind, JsonObject resolved)
    {
        IEnumerable<ModelPlace> At(string pointer, JsonNode? node, ModelKind modelKind, ModelCapabilities needs) =>
            Doc.Text(node) is { } target && !Doc.IsParameter(target) ? [new ModelPlace(pointer, target, modelKind, needs)] : [];

        return kind switch
        {
            TemplateKind.Ingestion => At("/models/chat", Doc.At(resolved, "models", "chat"), ModelKind.Chat, ModelCapabilities.None)
                .Concat(At("/models/embedding", Doc.At(resolved, "models", "embedding"), ModelKind.Embedding, ModelCapabilities.None))
                .Concat(At("/models/vision", Doc.At(resolved, "models", "vision"), ModelKind.Chat, ModelCapabilities.Vision))
                .Concat(Doc.Items(resolved, "stages", "enrich").SelectMany(entry => At(entry.Pointer + "/model", entry.Item["model"], ModelKind.Chat, ModelCapabilities.None)))
                .ToList(),
            TemplateKind.Extraction => [.. At("/model", resolved["model"], ModelKind.Chat, ModelCapabilities.StructuredOutput)],
            TemplateKind.Compilation => [.. At("/model", resolved["model"], ModelKind.Chat, ModelCapabilities.None)],
            TemplateKind.Retrieval => At("/answer/model", Doc.At(resolved, "answer", "model"), ModelKind.Chat, ModelCapabilities.None)
                .Concat(At("/settings/rerankModel", Doc.At(resolved, "settings", "rerankModel"), ModelKind.Rerank, ModelCapabilities.None))
                .Concat(At("/settings/queryModel", Doc.At(resolved, "settings", "queryModel"), ModelKind.Chat, ModelCapabilities.None))
                .ToList(),
            _ => [],
        };
    }
}

/// <summary>TPL-501: each model target parses.</summary>
internal sealed class ModelTargetsRule : ITemplateRule
{
    public string Code => "TPL-501";

    public int Pass => 5;

    public bool AppliesTo(TemplateKind kind) => kind is TemplateKind.Ingestion or TemplateKind.Extraction or TemplateKind.Compilation or TemplateKind.Retrieval;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        foreach (var use in ModelPlaces.Of(context.Kind, context.Resolved))
        {
            if (ModelTarget.IsValid(use.Target))
            {
                context.Pin("models", use.Target);
            }
            else
            {
                context.Error(Code, use.Pointer, $"'{use.Target}' is not a model target.", "Write route:<name>, default:<kind> or connection/model.");
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>TPL-502 and TPL-503: each model target resolves in the tenant's settings of Prism Gateway, with the capabilities its use needs.</summary>
internal sealed class ModelResolutionRule(IModelResolver models) : ITemplateRule
{
    public string Code => "TPL-502";

    public int Pass => 5;

    public bool AppliesTo(TemplateKind kind) => kind is TemplateKind.Ingestion or TemplateKind.Extraction or TemplateKind.Compilation or TemplateKind.Retrieval;

    public async ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        foreach (var use in ModelPlaces.Of(context.Kind, context.Resolved).Where(use => ModelTarget.IsValid(use.Target)))
        {
            ModelFacts facts;
            try
            {
                facts = await models.DescribeAsync(use.Target, use.Kind, cancellationToken).ConfigureAwait(false);
            }
            catch (ModelUnavailableException exception)
            {
                context.ErrorWhenPublishing(Code, use.Pointer, $"'{use.Target}' does not resolve in this tenant's model settings: {exception.Message}", "Define the route in Prism Gateway, or name a model.");
                continue;
            }

            if (use.Needs != ModelCapabilities.None && !facts.Descriptor.Capabilities.HasFlag(use.Needs))
            {
                context.Error("TPL-503", use.Pointer, $"The model '{facts.Reference}' lacks what this use needs: {use.Needs}.");
            }
        }
    }
}

/// <summary>TPL-601: an ingestion template has, after resolution, the stages parse, chunk, embed and index.</summary>
internal sealed class IngestionStagesRule : ITemplateRule
{
    public string Code => "TPL-601";

    public int Pass => 6;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Ingestion;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        foreach (var stage in new[] { "parse", "chunk", "embed", "index" })
        {
            if (Doc.At(context.Resolved, "stages", stage) is null)
            {
                context.Error(Code, "/stages", $"The stage '{stage}' is missing.", "Extend a built-in ingestion template, or add the stage.");
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>TPL-602: <c>match</c> is well formed, and a metadata condition's operator fits its value.</summary>
internal sealed class MatchRule : ITemplateRule
{
    public string Code => "TPL-602";

    public int Pass => 6;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Ingestion;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.Resolved["match"] is not JsonObject match)
        {
            return ValueTask.CompletedTask;
        }

        foreach (var (value, pointer, _, _) in Doc.Strings(match, "mediaTypes"))
        {
            if (!Doc.MediaType().IsMatch(value))
            {
                context.Error(Code, "/match" + pointer, $"'{value}' is not a media type; '*' is allowed after the slash only.");
            }
        }

        if (match["path"] is { } path && (Doc.Text(path) is not { Length: > 0 } glob || glob.Contains('\\', StringComparison.Ordinal)))
        {
            context.Error(Code, "/match/path", "The path is a glob with forward slashes, such as contracts/**/*.pdf.");
        }

        if (match["metadata"] is JsonObject metadata)
        {
            var groups = metadata.Where(pair => pair.Key is "all" or "any").ToList();
            if (groups.Count != 1 || metadata.Count != 1)
            {
                context.Error(Code, "/match/metadata", "A metadata condition is { \"all\": […] } or { \"any\": […] }.");
            }

            foreach (var (key, list) in groups)
            {
                for (var index = 0; list is JsonArray conditions && index < conditions.Count; index++)
                {
                    var pointer = $"/match/metadata/{key}/{index}";
                    if (conditions[index] is not JsonObject condition || Doc.Text(condition["key"]) is not { Length: > 0 } || Doc.Text(condition["operator"]) is not { } op)
                    {
                        context.Error(Code, pointer, "A condition is { key, operator, value }.");
                        continue;
                    }

                    if (!TemplateBounds.MetadataOperators.Contains(op))
                    {
                        context.Error(Code, pointer + "/operator", $"'{op}' is not an operator of the metadata filter: {string.Join(", ", TemplateBounds.MetadataOperators)}.");
                    }
                    else if (op is "in" or "not in" && condition["value"] is not JsonArray)
                    {
                        context.Error(Code, pointer + "/value", $"The operator '{op}' takes a list.");
                    }
                    else if (op is ">" or "≥" or "<" or "≤" && !(condition["value"] is JsonValue bound && bound.GetValueKind() is JsonValueKind.Number or JsonValueKind.String))
                    {
                        context.Error(Code, pointer + "/value", $"The operator '{op}' takes a number or a date.");
                    }
                    else if (op is "is empty" or "is not empty" && condition["value"] is not null)
                    {
                        context.Error(Code, pointer + "/value", $"The operator '{op}' takes no value.");
                    }
                }
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>TPL-603: an ingestion template names no extraction of the scope <c>message</c> or <c>dataset</c>.</summary>
internal sealed class IngestionExtractionScopeRule(ITemplateResolver resolver) : ITemplateRule
{
    public string Code => "TPL-603";

    public int Pass => 6;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Ingestion;

    public async ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        foreach (var use in TemplateReferencesRule.Uses(TemplateKind.Ingestion, context.Resolved).Where(use => use.Target == TemplateKind.Extraction).ToList())
        {
            var extraction = await resolver.ResolveAsync(TemplateKind.Extraction, use.Value, forNewPin: false, cancellationToken).ConfigureAwait(false);
            if (extraction.IsSuccess && extraction.Value.Document.TryGetProperty("scope", out var scope) && scope.GetString() is "message" or "dataset")
            {
                context.Error(Code, use.Pointer, $"'{use.Value}' extracts at the scope '{scope.GetString()}': an ingestion run extracts from chunks and documents.");
            }
        }
    }
}

/// <summary>The output schema of an extraction, and what structured output supports.</summary>
internal static class OutputSchemaRules
{
    public static readonly IReadOnlySet<string> Supported = new HashSet<string>(StringComparer.Ordinal)
    {
        "type", "properties", "items", "required", "description", "enum", "format", "additionalProperties", "title", "minItems", "maxItems",
    };

    public static readonly IReadOnlySet<string> Types = new HashSet<string>(StringComparer.Ordinal) { "object", "array", "string", "number", "integer", "boolean", "null" };

    /// <summary>The schema of a field of the output, by a dotted path; null when the schema has no such field.</summary>
    public static JsonObject? FieldSchema(JsonObject resolved, string field)
    {
        var schema = Doc.Object(Doc.At(resolved, "output", "schema"));
        foreach (var part in field.Split('.'))
        {
            if (schema is null)
            {
                return null;
            }

            if (Doc.Text(schema["type"]) == "array" && schema["items"] is JsonObject items)
            {
                schema = items;
            }

            schema = Doc.Object(Doc.At(schema, "properties", part));
        }

        return schema;
    }
}

/// <summary>TPL-611: an extraction's output schema uses only what structured output supports.</summary>
internal sealed class OutputSchemaSubsetRule : ITemplateRule
{
    public string Code => "TPL-611";

    public int Pass => 6;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Extraction;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        if (Doc.Object(Doc.At(context.Resolved, "output", "schema")) is { } schema)
        {
            Walk(context, schema, "/output/schema");
        }

        return ValueTask.CompletedTask;
    }

    private void Walk(RuleContext context, JsonObject schema, string pointer)
    {
        foreach (var (keyword, value) in schema)
        {
            if (!OutputSchemaRules.Supported.Contains(keyword))
            {
                context.Error(Code, $"{pointer}/{keyword}", $"Structured output does not support '{keyword}'.", "Use type, properties, items, required, description, enum and format.");
            }
            else if (keyword == "type" && Doc.Text(value) is { } type && !OutputSchemaRules.Types.Contains(type))
            {
                context.Error(Code, $"{pointer}/type", $"'{type}' is not a JSON type.");
            }
            else if (keyword == "properties" && value is JsonObject properties)
            {
                foreach (var (name, property) in properties)
                {
                    if (property is JsonObject child)
                    {
                        Walk(context, child, $"{pointer}/properties/{name}");
                    }
                }
            }
            else if (keyword == "items" && value is JsonObject items)
            {
                Walk(context, items, $"{pointer}/items");
            }
            else if (keyword == "additionalProperties" && !(value is JsonValue flag && flag.GetValueKind() is JsonValueKind.True or JsonValueKind.False))
            {
                context.Error(Code, $"{pointer}/additionalProperties", "Structured output takes additionalProperties as true or false only.");
            }
        }
    }
}

/// <summary>TPL-612: <c>map</c> names fields that the output schema has.</summary>
internal sealed class MapFieldsRule : ITemplateRule
{
    public string Code => "TPL-612";

    public int Pass => 6;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Extraction;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.Resolved["map"] is JsonObject map)
        {
            foreach (var (field, _) in map)
            {
                if (OutputSchemaRules.FieldSchema(context.Resolved, field) is null)
                {
                    context.Error(Code, "/map/" + field.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal), $"The output schema has no field '{field}'.");
                }
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>TPL-613: the target fits the scope and the schema.</summary>
internal sealed class TargetShapeRule : ITemplateRule
{
    public string Code => "TPL-613";

    public int Pass => 6;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Extraction;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        var target = Doc.Text(Doc.At(context.Resolved, "output", "target"));
        var schema = Doc.Object(Doc.At(context.Resolved, "output", "schema"));
        var scope = Doc.Text(context.Resolved["scope"]);
        switch (target)
        {
            case "graph":
                if (!HasList(schema, "entities") || !HasList(schema, "relations"))
                {
                    context.Error(Code, "/output/schema", "A graph extraction's schema has the lists 'entities' and 'relations'.", "Start from builtin/entities-and-relations, or add both lists.");
                }

                break;
            case "claims":
                if (Doc.Object(Doc.At(schema ?? [], "properties", "claims", "items", "properties")) is not { } claim || !claim.ContainsKey("statement") || !claim.ContainsKey("quote"))
                {
                    context.Error(Code, "/output/schema", "A claims extraction's schema has a list 'claims' whose items have a 'statement' and a 'quote'.");
                }

                break;
            case "metadata":
                if (schema is not null && Doc.Object(schema["properties"]) is { } fields && fields.Any(pair => Doc.Text(Doc.Object(pair.Value)?["type"]) is "object" or "array" && !IsListOfScalars(Doc.Object(pair.Value))))
                {
                    context.Error(Code, "/output/schema", "A metadata extraction's schema is a flat object of typed fields: strings, numbers, booleans, or lists of them.");
                }

                if (scope is "message" or "dataset")
                {
                    context.Error(Code, "/scope", $"Metadata is written to a document or a chunk, not at the scope '{scope}'.");
                }

                break;
            case "memory":
                if (scope != "message")
                {
                    context.Error(Code, "/scope", "A memory extraction reads messages: its scope is 'message'.");
                }

                break;
        }

        return ValueTask.CompletedTask;
    }

    private static bool HasList(JsonObject? schema, string name) => Doc.Text(Doc.At(schema ?? [], "properties", name, "type")) == "array";

    private static bool IsListOfScalars(JsonObject? schema) =>
        schema is not null && Doc.Text(schema["type"]) == "array" && Doc.Text(Doc.At(schema, "items", "type")) is "string" or "number" or "integer" or "boolean";
}

/// <summary>TPL-614: an extraction has a skill or inline instructions, and not both.</summary>
internal sealed class SkillOrInstructionsRule : ITemplateRule
{
    public string Code => "TPL-614";

    public int Pass => 6;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Extraction;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        var skill = context.Resolved["skill"] is not null;
        var instructions = context.Resolved["instructions"] is not null;
        if (skill == instructions)
        {
            context.Error(Code, skill ? "/instructions" : "/skill", skill ? "An extraction has a skill or instructions, not both." : "An extraction needs a skill or instructions.");
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>TPL-643: an extraction that names an ontology has the target <c>graph</c>.</summary>
internal sealed class OntologyTargetRule : ITemplateRule
{
    public string Code => "TPL-643";

    public int Pass => 6;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Extraction;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.Resolved["ontology"] is not null && Doc.Text(Doc.At(context.Resolved, "output", "target")) != "graph")
        {
            context.Error(Code, "/ontology", "Only a graph extraction takes an ontology.", "Set output.target to 'graph', or remove the ontology.");
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>TPL-621: a dataset-scope compiler that needs another has it in the same template (communities need the graph).</summary>
internal sealed class CompilerDependenciesRule : ITemplateRule
{
    private static readonly (string Compiler, string Needs)[] _needs = [("compilation.communities", "compilation.graph")];

    public string Code => "TPL-621";

    public int Pass => 6;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Compilation;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        var named = Doc.Items(context.Resolved, "compilers").Select(entry => (Id: Doc.Text(entry.Item["compiler"]), entry.Pointer)).ToList();
        foreach (var (compiler, needs) in _needs)
        {
            foreach (var entry in named.Where(entry => entry.Id == compiler))
            {
                if (!named.Any(other => other.Id == needs))
                {
                    context.Error(Code, entry.Pointer + "/compiler", $"'{compiler}' needs '{needs}' in the same template.");
                }
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>TPL-631 and TPL-632: a retrieval template's datasets exist, can be read, share one embedding model, and have what the strategy needs.</summary>
internal sealed class RetrievalDatasetsRule(IStrategyCatalogue strategies, IServiceProvider services) : ITemplateRule
{
    public string Code => "TPL-631";

    public int Pass => 6;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Retrieval;

    public async ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        if (services.GetService(typeof(ITemplateDatasets)) is not ITemplateDatasets datasets)
        {
            return;
        }

        var found = new List<(TemplateDataset Dataset, string Pointer)>();
        foreach (var (value, pointer, _, _) in Doc.Strings(context.Resolved, "datasets").Concat(Doc.Strings(context.Resolved, "fallbackDatasets")))
        {
            if (Doc.IsParameter(value))
            {
                continue;
            }

            var dataset = await datasets.FindAsync(value, cancellationToken).ConfigureAwait(false);
            if (dataset is null)
            {
                context.ErrorWhenPublishing(Code, pointer, $"'{value}' names no dataset that you can read.");
            }
            else
            {
                found.Add((dataset, pointer));
            }
        }

        var models = found.Select(entry => entry.Dataset.EmbeddingModel).Where(model => model is not null).Distinct(StringComparer.Ordinal).ToList();
        if (models.Count > 1)
        {
            context.Error(Code, "/datasets", $"The datasets use different embedding models ({string.Join(", ", models)}); a retrieval searches one vector space.");
        }

        if (Doc.Text(context.Resolved["strategy"]) is { } id && strategies.Strategies.FirstOrDefault(strategy => strategy.Id == id) is { } strategy)
        {
            foreach (var (dataset, pointer) in found.Where(entry => entry.Dataset.Facts is not null))
            {
                foreach (var missing in strategy.Requires.Except(dataset.Facts!, StringComparer.Ordinal))
                {
                    context.Error("TPL-632", pointer, $"The strategy '{id}' needs {missing}, which the dataset '{dataset.Name}' does not have.");
                }
            }
        }
    }
}

/// <summary>TPL-633: the strategy is available in this host.</summary>
internal sealed class StrategyAvailableRule(IStrategyCatalogue strategies, HostCapabilities host) : ITemplateRule
{
    public string Code => "TPL-633";

    public int Pass => 6;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Retrieval;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        if (Doc.Text(context.Resolved["strategy"]) is not { } id || strategies.Strategies.FirstOrDefault(strategy => strategy.Id == id) is not { } strategy)
        {
            return ValueTask.CompletedTask;
        }

        if (strategy.Unavailable is { } reason)
        {
            context.Error(Code, "/strategy", $"The strategy '{id}' is not available in this host: {reason}");
        }
        else if (id == "agentic" && !host.AgenticRetriever)
        {
            context.Error(Code, "/strategy", "The strategy 'agentic' needs the host's agentic retriever, which this host does not supply.");
        }
        else if (id == "corrective" && Doc.Text(Doc.At(context.Resolved, "corrective", "fallback")) == "web" && !host.WebSearch)
        {
            context.Error(Code, "/corrective/fallback", "A corrective strategy that falls back to the web needs a web search provider, which this host does not load.");
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>TPL-641 and TPL-642: an ontology's names are unique, its relations name declared types, and its normalising functions accept its attributes' types.</summary>
internal sealed class OntologyRule(IFunctionCatalogue functions) : ITemplateRule
{
    public string Code => "TPL-641";

    public int Pass => 6;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Ontology;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        foreach (var finding in OntologyModel.From(context.Resolved).Findings)
        {
            if (finding.Severity == FindingSeverity.Error)
            {
                context.Error(finding.Code, finding.Pointer, finding.Message, finding.Fix);
            }
            else
            {
                context.Warning(finding.Code, finding.Pointer, finding.Message, finding.Fix);
            }
        }

        foreach (var (type, typePointer) in Doc.Items(context.Resolved, "entityTypes"))
        {
            foreach (var (attribute, pointer) in Doc.Items(type, "attributes"))
            {
                if (Doc.Text(attribute["normalise"]) is { } normalise && FunctionReferencesRule.Parse(normalise) is { } reference
                    && functions.Find(reference.Id, reference.Version) is { } function
                    && Doc.Text(attribute["type"]) is { } attributeType
                    && ValueType(function.Descriptor.InputSchema.Root) is { } input
                    && input != (attributeType == "date" ? "string" : attributeType) && !(input == "number" && attributeType == "integer"))
                {
                    context.Error("TPL-642", $"{typePointer}{pointer}/normalise", $"The function '{normalise}' takes a {input}, and the attribute is a {attributeType}.");
                }
            }
        }

        return ValueTask.CompletedTask;
    }

    // The type of the value a normalising function is given: a function takes an object whose `value` is the attribute's
    // value (as dates.normalise@1 and text.normalise@1 do), so its `value` member's type when it has one, else its own.
    private static string? ValueType(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        if (type.GetString() != "object")
        {
            return type.GetString();
        }

        return schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
            && properties.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Object
            && value.TryGetProperty("type", out var valueType) && valueType.ValueKind == JsonValueKind.String
                ? valueType.GetString()
                : null;
    }
}

/// <summary>TPL-651 to TPL-653: a profile's parameters, bindings and references (the profile model's own checks).</summary>
internal sealed class ProfileRule : ITemplateRule
{
    public string Code => "TPL-651";

    public int Pass => 6;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Profile;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        foreach (var finding in ProfileModel.From(context.Resolved).Validate())
        {
            if (finding.Severity == FindingSeverity.Error)
            {
                context.Error(finding.Code, finding.Pointer, finding.Message, finding.Fix);
            }
            else
            {
                context.Warning(finding.Code, finding.Pointer, finding.Message, finding.Fix);
            }
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>TPL-701: budgets and limits are within this deployment's.</summary>
internal sealed class BoundsRule : ITemplateRule
{
    public string Code => "TPL-701";

    public int Pass => 7;

    public bool AppliesTo(TemplateKind kind) => kind is TemplateKind.Ingestion or TemplateKind.Extraction or TemplateKind.Retrieval;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        void Check(string pointer, JsonNode? node, double bound, string what)
        {
            if (node is JsonValue value && value.TryGetValue<double>(out var number) && (number <= 0 || number > bound))
            {
                context.Error(Code, pointer, $"{what} is from 1 to {bound.ToString(System.Globalization.CultureInfo.InvariantCulture)} in this deployment.");
            }
        }

        switch (context.Kind)
        {
            case TemplateKind.Ingestion:
                Check("/budgets/pages", Doc.At(context.Resolved, "budgets", "pages"), TemplateBounds.Pages, "A page budget");
                Check("/budgets/images", Doc.At(context.Resolved, "budgets", "images"), TemplateBounds.Images, "An image budget");
                Check("/budgets/tokens", Doc.At(context.Resolved, "budgets", "tokens"), TemplateBounds.Tokens, "A token budget");
                Check("/budgets/minutes", Doc.At(context.Resolved, "budgets", "minutes"), TemplateBounds.Minutes, "A time budget in minutes");
                break;
            case TemplateKind.Extraction:
                Check("/limits/maxOutputTokens", Doc.At(context.Resolved, "limits", "maxOutputTokens"), TemplateBounds.ExtractionMaxOutputTokens, "maxOutputTokens");
                Check("/limits/timeoutSeconds", Doc.At(context.Resolved, "limits", "timeoutSeconds"), TemplateBounds.TimeoutSeconds, "timeoutSeconds");
                break;
            case TemplateKind.Retrieval:
                Check("/limits/timeoutSeconds", Doc.At(context.Resolved, "limits", "timeoutSeconds"), TemplateBounds.TimeoutSeconds, "timeoutSeconds");
                Check("/limits/maxModelCalls", Doc.At(context.Resolved, "limits", "maxModelCalls"), TemplateBounds.RetrievalModelCalls, "maxModelCalls");
                Check("/limits/maxTokens", Doc.At(context.Resolved, "limits", "maxTokens"), TemplateBounds.RetrievalTokens, "maxTokens");
                break;
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>TPL-702: an extraction's rounds are at most 5, and its tools at most 16.</summary>
internal sealed class ExtractionLimitsRule : ITemplateRule
{
    public string Code => "TPL-702";

    public int Pass => 7;

    public bool AppliesTo(TemplateKind kind) => kind == TemplateKind.Extraction;

    public ValueTask CheckAsync(RuleContext context, CancellationToken cancellationToken)
    {
        if (Doc.At(context.Resolved, "limits", "rounds") is JsonValue rounds && rounds.TryGetValue<int>(out var count) && (count < 0 || count > TemplateBounds.ExtractionRounds))
        {
            context.Error(Code, "/limits/rounds", $"An extraction takes from 0 to {TemplateBounds.ExtractionRounds} rounds of tool calls.");
        }

        if (context.Resolved["tools"] is JsonArray tools && tools.Count > TemplateBounds.ExtractionTools)
        {
            context.Error(Code, "/tools", $"An extraction offers the model at most {TemplateBounds.ExtractionTools} tools.");
        }

        return ValueTask.CompletedTask;
    }
}
