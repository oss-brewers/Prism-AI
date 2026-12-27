using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Prism.Studio.Canvas.References;

/// <summary>One step of a reference's path: a property, or an index into an array.</summary>
public abstract record PathSegment;

/// <summary>A property of an object.</summary>
/// <param name="Name">The property's name.</param>
public sealed record PropertySegment(string Name) : PathSegment
{
    /// <summary>True when it was written after a dot, where the grammar asks for a name; false for a quoted index, <c>["any text"]</c>.</summary>
    public bool Dotted { get; init; }

    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>An element of an array.</summary>
/// <param name="Index">Its index, from zero.</param>
public sealed record IndexSegment(int Index) : PathSegment
{
    /// <inheritdoc />
    public override string ToString() => $"[{Index.ToString(CultureInfo.InvariantCulture)}]";
}

/// <summary>
/// A reference to a value of a run, <c>{{root.path}}</c> (L03, section 2.1): the root is a scope (<c>sys</c>, <c>conv</c>, <c>env</c>,
/// <c>loop</c>, <c>item</c>) or a node id; the path uses dot and index access.
/// </summary>
/// <param name="Root">The scope or the node id.</param>
/// <param name="Path">The path below the root.</param>
/// <param name="Position">Where it starts in the text it was read from.</param>
public sealed record VariableReference(string Root, IReadOnlyList<PathSegment> Path, int Position)
{
    /// <summary>The first property of the path: the variable of a scope or the output of a node; null when the path is empty or starts with an index.</summary>
    public string? Name => Path.Count > 0 && Path[0] is PropertySegment first ? first.Name : null;

    /// <summary>The reference as it is written, without the braces.</summary>
    public string Text
    {
        get
        {
            var text = new StringBuilder(Root);
            foreach (var segment in Path)
            {
                text.Append(segment is PropertySegment property ? $".{property.Name}" : segment.ToString());
            }

            return text.ToString();
        }
    }

    /// <inheritdoc />
    public override string ToString() => $"{{{{{Text}}}}}";
}

/// <summary>A fault in the references of a text.</summary>
/// <param name="Position">Where it is, from zero.</param>
/// <param name="Message">What is wrong.</param>
public sealed record ReferenceError(int Position, string Message);

/// <summary>What <see cref="ReferenceParser"/> found in a text.</summary>
/// <param name="References">The references, in the order they appear.</param>
/// <param name="Errors">The faults.</param>
/// <param name="Whole">The reference the text consists of, alone and without filters, whose value replaces the text with its own type; null otherwise.</param>
/// <param name="IsTemplate">True when the text has a tag or an output to render; false for plain text.</param>
public sealed record ParsedText(IReadOnlyList<VariableReference> References, IReadOnlyList<ReferenceError> Errors, VariableReference? Whole, bool IsTemplate)
{
    /// <summary>Plain text: nothing to resolve.</summary>
    public static ParsedText Plain { get; } = new([], [], null, false);

    /// <summary>The names of the filters the text applies, in the order they appear.</summary>
    public IReadOnlyList<string> Filters { get; init; } = [];
}

/// <summary>
/// Finds the references in a configuration value (moved; T5.4 holds it to the grammar of L03, section 2.1). The text is read as a Liquid
/// template: a reference is a path in an output, <c>{{ kb.results[0].content | truncate: 80 }}</c>, or in a tag's expression,
/// <c>{% if conv.tier == "gold" %}</c>. Names a template binds itself (<c>for</c>) are not references, filter names are not, and a
/// <c>{% raw %}</c> block escapes its braces. A root is a node id (a letter, then letters, digits, <c>-</c> and <c>_</c>); a name after a dot
/// is a letter or <c>_</c>, then letters, digits and <c>_</c>; a filter is one of <see cref="TemplateFilters.Allowed"/>. What breaks these is
/// reported with its position.
/// </summary>
public static partial class ReferenceParser
{
    private static readonly FrozenSet<string> _keywords = new[]
    {
        "and", "or", "not", "contains", "in", "true", "false", "nil", "null", "empty", "blank", "reversed", "limit", "offset", "cols", "with", "as", "for", "else", "by",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> _binding = new[] { "for", "tablerow" }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> _declaring = new[] { "assign", "capture", "increment", "decrement" }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FrozenSet<string> _plainBlocks = new[] { "raw", "comment", "doc" }.ToFrozenSet(StringComparer.Ordinal);

    // The operators and punctuation of Liquid expressions.
    private static readonly FrozenSet<string> _symbols = new[] { "|", ":", ",", "=", "==", "!=", "<>", "<", ">", "<=", ">=", "(", ")", "..", "-", "[", "]" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Parses a text.</summary>
    public static ParsedText Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.Contains("{{", StringComparison.Ordinal) && !text.Contains("{%", StringComparison.Ordinal))
        {
            return ParsedText.Plain;
        }

        var references = new List<VariableReference>();
        var errors = new List<ReferenceError>();
        var filters = new List<string>();
        var locals = new HashSet<string>(StringComparer.Ordinal);
        var outputs = 0;
        var tags = 0;
        var position = 0;
        while (position < text.Length)
        {
            var output = text.IndexOf("{{", position, StringComparison.Ordinal);
            var tag = text.IndexOf("{%", position, StringComparison.Ordinal);
            if (output < 0 && tag < 0)
            {
                break;
            }

            if (tag >= 0 && (output < 0 || tag < output))
            {
                tags++;
                var close = text.IndexOf("%}", tag + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    errors.Add(new ReferenceError(tag, "The tag opened here is not closed with '%}'."));
                    break;
                }

                var body = Trim(text, tag + 2, close, out var bodyStart);
                var name = TagName(body);
                if (_plainBlocks.Contains(name))
                {
                    var end = EndOf(text, close + 2, "end" + name);
                    if (end < 0)
                    {
                        errors.Add(new ReferenceError(tag, $"The '{name}' block opened here is not closed with 'end{name}'."));
                        break;
                    }

                    position = end;
                    continue;
                }

                Expression(body[name.Length..], bodyStart + name.Length, name, locals, references, errors, filters);
                position = close + 2;
            }
            else
            {
                outputs++;
                var close = text.IndexOf("}}", output + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    errors.Add(new ReferenceError(output, "The reference opened here is not closed with '}}'."));
                    break;
                }

                var body = Trim(text, output + 2, close, out var bodyStart);
                if (body.Length == 0)
                {
                    errors.Add(new ReferenceError(output, "The braces hold no reference."));
                }
                else
                {
                    Expression(body, bodyStart, null, locals, references, errors, filters);
                }

                position = close + 2;
            }
        }

        VariableReference? whole = null;
        if (outputs == 1 && tags == 0 && errors.Count == 0 && references.Count == 1 && WholePattern().Match(text) is { Success: true } match && !match.Groups["body"].Value.Contains('|', StringComparison.Ordinal))
        {
            whole = references[0];
        }

        return new ParsedText(references, errors, whole, IsTemplate: outputs + tags > 0) { Filters = filters };
    }

    // The body between the delimiters, without whitespace control or spaces, and where it starts.
    private static string Trim(string text, int start, int end, out int bodyStart)
    {
        if (start < end && text[start] == '-')
        {
            start++;
        }

        if (end > start && text[end - 1] == '-')
        {
            end--;
        }

        while (start < end && char.IsWhiteSpace(text[start]))
        {
            start++;
        }

        while (end > start && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        bodyStart = start;
        return text[start..end];
    }

    private static string TagName(string body)
    {
        var length = 0;
        while (length < body.Length && (char.IsLetterOrDigit(body[length]) || body[length] is '_' or '#'))
        {
            length++;
        }

        return body[..length];
    }

    // Where the end tag of a block ends, or -1.
    private static int EndOf(string text, int from, string endTag)
    {
        var match = new Regex(@"\{%-?\s*" + endTag + @"\s*-?%\}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)).Match(text, from);
        return match.Success ? match.Index + match.Length : -1;
    }

    // Reads the paths of an expression: those that are references are added, the names it binds become locals.
    private static void Expression(string body, int offset, string? tag, HashSet<string> locals, List<VariableReference> references, List<ReferenceError> errors, List<string> filters)
    {
        var tokens = Tokens(body, offset, errors);
        if (tokens is null)
        {
            return;
        }

        var start = 0;
        if (tag is not null && _declaring.Contains(tag) && tokens.Count > 0 && tokens[0].Kind == TokenKind.Path)
        {
            locals.Add(tokens[0].Text);
            start = 1;
        }
        else if (tag is not null && _binding.Contains(tag) && tokens.Count > 0 && tokens[0].Kind == TokenKind.Path)
        {
            locals.Add(tokens[0].Text);
            locals.Add("forloop");
            locals.Add("tablerowloop");
            start = 1;
        }

        for (var index = start; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token.Kind != TokenKind.Path)
            {
                continue;
            }

            var afterPipe = index > 0 && tokens[index - 1] is { Kind: TokenKind.Symbol, Text: "|" };
            var beforeColon = index + 1 < tokens.Count && tokens[index + 1] is { Kind: TokenKind.Symbol, Text: ":" };
            if (afterPipe)
            {
                filters.Add(token.Text);
                if (!TemplateFilters.Allowed.Contains(token.Text))
                {
                    errors.Add(new ReferenceError(token.Position, $"The filter '{token.Text}' is not one a template may use."));
                }

                continue;
            }

            if (beforeColon)
            {
                continue;
            }

            if (ParsePath(token.Text, token.Position, errors) is { } reference && !_keywords.Contains(reference.Root) && !locals.Contains(reference.Root))
            {
                if (!RootPattern().IsMatch(reference.Root))
                {
                    errors.Add(new ReferenceError(token.Position, $"'{reference.Root}' is not a node id or a scope: a letter, then letters, digits, '-' and '_'."));
                    continue;
                }

                if (reference.Path.OfType<PropertySegment>().FirstOrDefault(p => p.Dotted && !NamePattern().IsMatch(p.Name)) is { } bad)
                {
                    errors.Add(new ReferenceError(token.Position, $"'{bad.Name}' in '{token.Text}' is not a name: a letter or '_', then letters, digits and '_'."));
                    continue;
                }

                references.Add(reference);
            }
        }
    }

    private enum TokenKind
    {
        Path,
        Literal,
        Symbol,
    }

    private sealed record Token(TokenKind Kind, string Text, int Position);

    private static List<Token>? Tokens(string body, int offset, List<ReferenceError> errors)
    {
        var tokens = new List<Token>();
        var index = 0;
        while (index < body.Length)
        {
            var character = body[index];
            if (char.IsWhiteSpace(character))
            {
                index++;
            }
            else if (character is '"' or '\'')
            {
                var end = body.IndexOf(character, index + 1, StringComparison.Ordinal);
                if (end < 0)
                {
                    errors.Add(new ReferenceError(offset + index, "The text opened here is not closed."));
                    return null;
                }

                tokens.Add(new Token(TokenKind.Literal, body[index..(end + 1)], offset + index));
                index = end + 1;
            }
            else if (char.IsDigit(character) || (character == '-' && index + 1 < body.Length && char.IsDigit(body[index + 1])))
            {
                var start = index++;
                while (index < body.Length && (char.IsDigit(body[index]) || body[index] == '.'))
                {
                    index++;
                }

                tokens.Add(new Token(TokenKind.Literal, body[start..index], offset + start));
            }
            else if (char.IsLetter(character) || character == '_')
            {
                var start = index;
                var depth = 0;
                while (index < body.Length)
                {
                    var current = body[index];
                    if (current == '[')
                    {
                        depth++;
                    }
                    else if (current == ']')
                    {
                        depth--;
                    }
                    else if (depth == 0 && !(char.IsLetterOrDigit(current) || current is '_' or '-' or '.' or '?'))
                    {
                        break;
                    }
                    else if (depth > 0 && current is '"' or '\'')
                    {
                        // A quote that is not closed runs to the end of the body; the step past it below then ends there.
                        var close = body.IndexOf(current, index + 1, StringComparison.Ordinal);
                        index = close < 0 ? body.Length - 1 : close;
                    }

                    index++;
                }

                tokens.Add(new Token(TokenKind.Path, body[start..index], offset + start));
            }
            else if (character == '(')
            {
                // A range, (1..5): its bounds are read as tokens of their own.
                tokens.Add(new Token(TokenKind.Symbol, "(", offset + index++));
            }
            else
            {
                var start = index++;
                if (index < body.Length && body[start] is '=' or '!' or '<' or '>' && body[index] == '=')
                {
                    index++;
                }
                else if (body[start] == '.' && index < body.Length && body[index] == '.')
                {
                    index++;
                }

                var symbol = body[start..index];
                if (!_symbols.Contains(symbol))
                {
                    errors.Add(new ReferenceError(offset + start, $"'{symbol}' cannot appear in '{body}'."));
                    return null;
                }

                tokens.Add(new Token(TokenKind.Symbol, symbol, offset + start));
            }
        }

        return tokens;
    }

    // Reads root.a.b[0]["c d"]; reports what is malformed.
    private static VariableReference? ParsePath(string text, int position, List<ReferenceError> errors)
    {
        var segments = new List<PathSegment>();
        var index = 0;
        var root = Identifier(text, ref index);
        if (root is null)
        {
            errors.Add(new ReferenceError(position, $"'{text}' does not start with a name."));
            return null;
        }

        while (index < text.Length)
        {
            var at = position + index;
            if (text[index] == '.')
            {
                index++;
                var name = Identifier(text, ref index);
                if (name is null)
                {
                    errors.Add(new ReferenceError(at, $"A name must follow the dot in '{text}'."));
                    return null;
                }

                segments.Add(new PropertySegment(name) { Dotted = true });
            }
            else if (text[index] == '[')
            {
                var close = text.IndexOf(']', index, StringComparison.Ordinal);
                if (close < 0)
                {
                    errors.Add(new ReferenceError(at, $"The index opened in '{text}' is not closed."));
                    return null;
                }

                var inner = text[(index + 1)..close].Trim();
                if (inner.Length >= 2 && inner[0] is '"' or '\'' && inner[^1] == inner[0])
                {
                    segments.Add(new PropertySegment(inner[1..^1]));
                }
                else if (int.TryParse(inner, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                {
                    segments.Add(new IndexSegment(number));
                }
                else
                {
                    errors.Add(new ReferenceError(at, $"The index '{inner}' in '{text}' is neither a whole number nor quoted text."));
                    return null;
                }

                index = close + 1;
            }
            else
            {
                errors.Add(new ReferenceError(at, $"'{text[index]}' cannot appear in the reference '{text}'."));
                return null;
            }
        }

        return new VariableReference(root, segments, position);
    }

    private static string? Identifier(string text, ref int index)
    {
        var start = index;
        if (index >= text.Length || !(char.IsLetter(text[index]) || text[index] == '_'))
        {
            return null;
        }

        while (index < text.Length && (char.IsLetterOrDigit(text[index]) || text[index] is '_' or '-' or '?'))
        {
            index++;
        }

        return text[start..index];
    }

    [GeneratedRegex(@"^\{\{-?\s*(?<body>[^{}]*?)\s*-?\}\}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex WholePattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex RootPattern();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NamePattern();
}
