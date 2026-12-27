using System.Globalization;
using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace PrismRag.Templates.Engine;

/// <summary>
/// Reads a template written in YAML into the JSON model (L04, section 1): mappings become objects, sequences arrays, and
/// plain scalars are typed by the YAML 1.2 core schema (null, booleans, integers, floats; everything else a string).
/// Quoted scalars are always strings. A template in YAML and its JSON form have the same identity.
/// </summary>
internal static class TemplateYaml
{
    /// <summary>The document's root, or null for an empty document.</summary>
    /// <param name="yaml">The YAML text.</param>
    /// <exception cref="FormatException">It is not YAML, holds more than one document, or uses anchors and aliases.</exception>
    public static JsonNode? Read(string yaml)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(yaml));
        }
        catch (YamlException exception)
        {
            throw new FormatException($"The template is not valid YAML at line {exception.Start.Line}, column {exception.Start.Column}: {exception.Message}", exception);
        }

        return stream.Documents.Count switch
        {
            0 => null,
            1 => Convert(stream.Documents[0].RootNode),
            _ => throw new FormatException("A template is one YAML document; this text holds several."),
        };
    }

    /// <summary>
    /// Writes a JSON document as YAML, for a client that asks for <c>application/yaml</c>. Strings are double-quoted, so
    /// that reading the YAML back gives the same JSON and the same identity.
    /// </summary>
    public static string Write(JsonNode? node)
    {
        var stream = new YamlStream(new YamlDocument(ToYaml(node)));
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        stream.Save(writer, assignAnchors: false);
        var text = writer.ToString();

        // YamlStream ends a document with "...", which a reader does not need.
        return text.EndsWith("...\n", StringComparison.Ordinal) ? text[..^4] : text.EndsWith("...\r\n", StringComparison.Ordinal) ? text[..^5] : text;
    }

    private static YamlNode ToYaml(JsonNode? node) => node switch
    {
        null => new YamlScalarNode("null") { Style = YamlDotNet.Core.ScalarStyle.Plain },
        JsonObject obj => new YamlMappingNode(obj.Select(pair => new KeyValuePair<YamlNode, YamlNode>(new YamlScalarNode(pair.Key), ToYaml(pair.Value)))),
        JsonArray array => new YamlSequenceNode(array.Select(ToYaml)),
        JsonValue value when value.GetValueKind() == System.Text.Json.JsonValueKind.String => new YamlScalarNode(value.GetValue<string>()) { Style = YamlDotNet.Core.ScalarStyle.DoubleQuoted },
        JsonValue value => new YamlScalarNode(value.ToJsonString()) { Style = YamlDotNet.Core.ScalarStyle.Plain },
        _ => throw new InvalidOperationException("Not a JSON node."),
    };

    private static JsonNode? Convert(YamlNode node) => node switch
    {
        YamlMappingNode mapping => Mapping(mapping),
        YamlSequenceNode sequence => new JsonArray([.. sequence.Children.Select(Convert)]),
        YamlScalarNode scalar => Scalar(scalar),
        _ => throw new FormatException("Anchors and aliases are not allowed in a template."),
    };

    private static JsonObject Mapping(YamlMappingNode mapping)
    {
        var result = new JsonObject();
        foreach (var (key, value) in mapping.Children)
        {
            if (key is not YamlScalarNode { Value: { } name })
            {
                throw new FormatException("A template's keys are plain strings.");
            }

            if (result.ContainsKey(name))
            {
                throw new FormatException($"The key '{name}' appears twice.");
            }

            result[name] = Convert(value);
        }

        return result;
    }

    private static JsonValue? Scalar(YamlScalarNode scalar)
    {
        var text = scalar.Value ?? string.Empty;
        if (scalar.Style is ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted or ScalarStyle.Literal or ScalarStyle.Folded)
        {
            return JsonValue.Create(text);
        }

        switch (text)
        {
            case "" or "~" or "null" or "Null" or "NULL":
                return null;
            case "true" or "True" or "TRUE":
                return JsonValue.Create(true);
            case "false" or "False" or "FALSE":
                return JsonValue.Create(false);
        }

        if (IsInteger(text) && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
        {
            return JsonValue.Create(integer);
        }

        if (IsFloat(text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) && double.IsFinite(real))
        {
            return JsonValue.Create(real);
        }

        return JsonValue.Create(text);
    }

    private static bool IsInteger(string text)
    {
        var digits = text.StartsWith('-', StringComparison.Ordinal) || text.StartsWith('+', StringComparison.Ordinal) ? text[1..] : text;
        return digits.Length > 0 && digits.All(char.IsAsciiDigit);
    }

    private static bool IsFloat(string text)
    {
        var body = text.StartsWith('-', StringComparison.Ordinal) || text.StartsWith('+', StringComparison.Ordinal) ? text[1..] : text;
        if (body.Length == 0 || !body.Any(char.IsAsciiDigit))
        {
            return false;
        }

        var startsWell = char.IsAsciiDigit(body[0]) || (body[0] == '.' && body.Length > 1 && char.IsAsciiDigit(body[1]));
        return startsWell && body.All(c => char.IsAsciiDigit(c) || c is '.' or 'e' or 'E' or '-' or '+');
    }
}
