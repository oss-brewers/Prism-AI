using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Kernel;

namespace Prism.Studio.Identity.Application;

using Error = Prism.Studio.Kernel.Error;
using ErrorKind = Prism.Studio.Kernel.ErrorKind;
using Result = Prism.Studio.Kernel.Result;
using ValidationError = Prism.Studio.Kernel.ValidationError;

/// <summary>The SCIM 2.0 schema and message URNs (RFC 7643, RFC 7644) the endpoints speak.</summary>
internal static class ScimSchemas
{
    public const string User = "urn:ietf:params:scim:schemas:core:2.0:User";
    public const string Group = "urn:ietf:params:scim:schemas:core:2.0:Group";
    public const string ListResponse = "urn:ietf:params:scim:api:messages:2.0:ListResponse";
    public const string PatchOp = "urn:ietf:params:scim:api:messages:2.0:PatchOp";
    public const string Error = "urn:ietf:params:scim:api:messages:2.0:Error";
    public const string ServiceProviderConfig = "urn:ietf:params:scim:schemas:core:2.0:ServiceProviderConfig";
    public const string ResourceType = "urn:ietf:params:scim:schemas:core:2.0:ResourceType";
    public const string Schema = "urn:ietf:params:scim:schemas:core:2.0:Schema";

    /// <summary>The media type of SCIM messages (RFC 7644, section 8.1).</summary>
    public const string MediaType = "application/scim+json";

    /// <summary>Where the SCIM endpoints are, under the API.</summary>
    public const string BasePath = "/api/v1/scim/v2";
}

/// <summary>A SCIM error (RFC 7644, section 3.12): an HTTP status, a SCIM error type where one applies, and a detail.</summary>
/// <param name="Status">The HTTP status.</param>
/// <param name="ScimType">The SCIM error type, such as <c>uniqueness</c> or <c>invalidFilter</c>.</param>
/// <param name="Detail">What went wrong, for a person.</param>
internal sealed record ScimError(int Status, string? ScimType, string Detail)
{
    public static ScimError NotFound(string what) => new(404, null, $"{what} does not exist.");

    public static ScimError InvalidValue(string detail) => new(400, "invalidValue", detail);

    public static ScimError InvalidSyntax(string detail) => new(400, "invalidSyntax", detail);

    public static ScimError InvalidFilter(string detail) => new(400, "invalidFilter", detail);

    public static ScimError InvalidPath(string detail) => new(400, "invalidPath", detail);

    public static ScimError Uniqueness(string detail) => new(409, "uniqueness", detail);

    public static ScimError Mutability(string detail) => new(400, "mutability", detail);

    /// <summary>A platform error as a SCIM error: validation is an invalid value, a conflict is a conflict, and so on.</summary>
    public static ScimError From(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Kind switch
        {
            ErrorKind.NotFound => new(404, null, error.Message),
            ErrorKind.Conflict => new(409, null, error.Message),
            ErrorKind.Validation => new(400, "invalidValue", error is ValidationError validation && validation.Errors.Count > 0 ? string.Join(" ", validation.Errors.SelectMany(pair => pair.Value)) : error.Message),
            _ => new(400, null, error.Message),
        };
    }

    public JsonObject ToJson() => new()
    {
        ["schemas"] = new JsonArray(ScimSchemas.Error),
        ["status"] = Status.ToString(CultureInfo.InvariantCulture),
        ["scimType"] = ScimType,
        ["detail"] = Detail,
    };
}

/// <summary>A comparison of a SCIM filter: an attribute path, an operator and, but for <c>pr</c>, a value.</summary>
/// <param name="Attribute">The attribute path, in lower case, such as <c>username</c> or <c>emails.value</c>.</param>
/// <param name="Operator">The operator, in lower case: <c>eq</c>, <c>ne</c>, <c>co</c>, <c>sw</c>, <c>ew</c> or <c>pr</c>.</param>
/// <param name="Value">The value compared with: a string, a Boolean, or null.</param>
internal sealed record ScimComparison(string Attribute, string Operator, object? Value)
{
    /// <summary>Whether one of an attribute's values satisfies the comparison; strings are compared without regard to case.</summary>
    public bool Matches(IEnumerable<object?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var present = values.Where(value => value is not null and not "").ToList();
        if (Operator == "pr")
        {
            return present.Count > 0;
        }

        if (Operator == "ne")
        {
            return !present.Exists(Equal);
        }

        return present.Exists(value => Operator switch
        {
            "eq" => Equal(value),
            "co" => value is string text && Value is string part && text.Contains(part, StringComparison.OrdinalIgnoreCase),
            "sw" => value is string text && Value is string start && text.StartsWith(start, StringComparison.OrdinalIgnoreCase),
            "ew" => value is string text && Value is string end && text.EndsWith(end, StringComparison.OrdinalIgnoreCase),
            _ => false,
        });
    }

    private bool Equal(object? value) => (value, Value) switch
    {
        (string text, string wanted) => string.Equals(text, wanted, StringComparison.OrdinalIgnoreCase),
        (bool flag, bool wanted) => flag == wanted,
        _ => false,
    };
}

/// <summary>
/// The SCIM filters the endpoints take (RFC 7644, section 3.4.2.2): comparisons joined by <c>and</c>, with the operators
/// <c>eq</c>, <c>ne</c>, <c>co</c>, <c>sw</c>, <c>ew</c> and <c>pr</c>, and a value filter of the form
/// <c>members[value eq "…"]</c> or <c>emails[type eq "work"].value eq "…"</c> read as the comparison of the sub-attribute.
/// This is the subset identity providers send to find a resource before they create it; <c>or</c>, <c>not</c>,
/// parentheses and the ordering operators are refused with <c>invalidFilter</c>.
/// </summary>
internal static class ScimFilter
{
    private static readonly string[] _operators = ["eq", "ne", "co", "sw", "ew", "pr"];

    /// <summary>The comparisons of a filter, all of which must hold; empty for no filter.</summary>
    public static Kernel.Result<IReadOnlyList<ScimComparison>> Parse(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return Result.Success<IReadOnlyList<ScimComparison>>([]);
        }

        var tokens = Tokenise(filter);
        if (tokens is null)
        {
            return Invalid("The filter has an unterminated string.");
        }

        var comparisons = new List<ScimComparison>();
        var position = 0;
        while (position < tokens.Count)
        {
            if (comparisons.Count > 0)
            {
                if (!string.Equals(tokens[position], "and", StringComparison.OrdinalIgnoreCase))
                {
                    return Invalid("Join comparisons with 'and'; 'or', 'not' and parentheses are not supported.");
                }

                position++;
            }

            if (position >= tokens.Count)
            {
                return Invalid("The filter ends after 'and'.");
            }

            var attribute = tokens[position++];
            if (attribute.StartsWith('(', StringComparison.Ordinal) || string.Equals(attribute, "not", StringComparison.OrdinalIgnoreCase))
            {
                return Invalid("'not' and parentheses are not supported.");
            }

            // A value filter, members[value eq "x"]: the bracket holds the comparison of the sub-attribute.
            var bracket = attribute.IndexOf('[', StringComparison.Ordinal);
            if (bracket > 0)
            {
                var parsed = ValueFilter(attribute, bracket);
                if (parsed.IsFailure)
                {
                    return parsed.Error;
                }

                if (parsed.Value.Outer is null)
                {
                    comparisons.Add(parsed.Value.Inner);
                    continue;
                }

                attribute = parsed.Value.Outer;
            }

            if (position >= tokens.Count || !_operators.Contains(tokens[position].ToLowerInvariant()))
            {
                return Invalid($"After '{attribute}' put one of eq, ne, co, sw, ew or pr.");
            }

            var op = tokens[position++].ToLowerInvariant();
            object? value = null;
            if (op != "pr")
            {
                if (position >= tokens.Count)
                {
                    return Invalid($"'{attribute} {op}' needs a value.");
                }

                var literal = Literal(tokens[position++]);
                if (literal.IsFailure)
                {
                    return literal.Error;
                }

                value = literal.Value;
            }

            comparisons.Add(new ScimComparison(attribute.ToLowerInvariant(), op, value));
        }

        return comparisons;
    }

    // members[value eq "x"] is the comparison members.value eq "x"; emails[type eq "work"].value is the path emails.value.
    private static Kernel.Result<(ScimComparison Inner, string? Outer)> ValueFilter(string text, int bracket)
    {
        var close = text.LastIndexOf(']', StringComparison.Ordinal);
        if (close < bracket)
        {
            return Invalid("A value filter needs its closing bracket.");
        }

        var parent = text[..bracket];
        var inner = Parse(text[(bracket + 1)..close]);
        if (inner.IsFailure)
        {
            return inner.Error;
        }

        if (inner.Value.Count != 1)
        {
            return Invalid("A value filter holds one comparison.");
        }

        var rest = text[(close + 1)..];
        if (rest.Length == 0)
        {
            var comparison = inner.Value[0];
            return (comparison with { Attribute = $"{parent}.{comparison.Attribute}".ToLowerInvariant() }, (string?)null);
        }

        // The bracket only narrows which value is meant; the comparison after it is on the sub-attribute named.
        return rest.StartsWith('.', StringComparison.Ordinal) ? (inner.Value[0], parent + rest) : Invalid("A value filter is followed by '.attribute' or nothing.");
    }

    private static Kernel.Result<object?> Literal(string token)
    {
        if (token.Length >= 2 && token[0] == '"')
        {
            return Result.Success<object?>(token[1..^1]);
        }

        return token.ToLowerInvariant() switch
        {
            "true" => Result.Success<object?>(true),
            "false" => Result.Success<object?>(false),
            "null" => Result.Success<object?>(null),
            _ => Invalid($"'{token}' is not a value: quote a string, or give true, false or null."),
        };
    }

    // Splits on white space outside strings and brackets; a string keeps its quotes and has its escapes resolved.
    private static List<string>? Tokenise(string filter)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var depth = 0;
        for (var index = 0; index < filter.Length; index++)
        {
            var character = filter[index];
            if (character == '"')
            {
                var end = index + 1;
                var text = new StringBuilder("\"");
                while (end < filter.Length && filter[end] != '"')
                {
                    if (filter[end] == '\\' && end + 1 < filter.Length)
                    {
                        end++;
                    }

                    text.Append(filter[end]);
                    end++;
                }

                if (end >= filter.Length)
                {
                    return null;
                }

                current.Append(depth > 0 ? '"' + text.ToString()[1..] + '"' : text.Append('"').ToString());
                index = end;
                continue;
            }

            depth += character switch { '[' => 1, ']' => -1, _ => 0 };
            if (char.IsWhiteSpace(character) && depth == 0)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(character);
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    private static Error Invalid(string detail) => Error.Validation("scim.invalid_filter", detail);
}

/// <summary>One operation of a SCIM PATCH (RFC 7644, section 3.5.2): add, replace or remove, a path, and a value.</summary>
/// <param name="Op">The operation, in lower case.</param>
/// <param name="Path">The attribute path, or null for an operation whose value is an object of attributes.</param>
/// <param name="Value">The value, if any.</param>
internal sealed record ScimPatchOperation(string Op, string? Path, JsonNode? Value);

/// <summary>Reads SCIM messages, as leniently as identity providers write them: case-insensitive names and operations, Booleans as strings.</summary>
internal static class ScimJson
{
    /// <summary>The operations of a PatchOp message.</summary>
    public static Kernel.Result<IReadOnlyList<ScimPatchOperation>> Operations(JsonObject body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (Member(body, "Operations") is not JsonArray operations)
        {
            return Error.Validation("scim.invalid_syntax", "A PATCH carries an 'Operations' array.");
        }

        var parsed = new List<ScimPatchOperation>();
        foreach (var node in operations)
        {
            var op = node is JsonObject named ? Text(Member(named, "op"))?.ToLowerInvariant() : null;
            if (node is not JsonObject operation || op is not ("add" or "replace" or "remove"))
            {
                return Error.Validation("scim.invalid_syntax", "Each operation has an 'op' of add, replace or remove.");
            }

            parsed.Add(new ScimPatchOperation(op, Text(Member(operation, "path")), Member(operation, "value")?.DeepClone()));
        }

        return parsed;
    }

    /// <summary>A member of an object by its name in any case.</summary>
    public static JsonNode? Member(JsonObject node, string name)
    {
        ArgumentNullException.ThrowIfNull(node);
        foreach (var (key, value) in node)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>A string value; a number or Boolean as its text.</summary>
    public static string? Text(JsonNode? node) => node is JsonValue value
        ? value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => value.ToJsonString(),
            _ => null,
        }
        : null;

    /// <summary>A Boolean value, also as the strings "true" and "false" some providers send.</summary>
    public static bool? Boolean(JsonNode? node) => node is JsonValue value
        ? value.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(value.GetValue<string>(), out var parsed) => parsed,
            _ => null,
        }
        : null;
}
