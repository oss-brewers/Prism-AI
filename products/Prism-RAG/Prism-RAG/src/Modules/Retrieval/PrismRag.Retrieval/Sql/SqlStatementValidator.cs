using System.Globalization;
using System.Text;

namespace PrismRag.Retrieval.Sql;

/// <summary>A statement checked for execution, or why it was refused.</summary>
/// <param name="Sql">The statement to run, its row limit injected; null when refused.</param>
/// <param name="Problem">Why it was refused; null when it may run.</param>
internal sealed record ValidatedStatement(string? Sql, string? Problem)
{
    public bool IsValid => Sql is not null;
}

/// <summary>
/// The check of a translated statement before it runs (design document 06, section 15, step 3): one <c>SELECT</c>, read
/// over the dataset's rows only (the relation <c>rows</c>, or a subquery of it), with no comment, no dollar quoting, no
/// statement after it, no data-modifying or locking clause and no function of the system's; the row limit is injected
/// around it. Text inside quoted strings is never read as SQL. The check refuses what it cannot be sure of: a statement
/// it refuses falls back to hybrid retrieval.
/// </summary>
internal static class SqlStatementValidator
{
    /// <summary>The relation the statement may read.</summary>
    public const string Relation = "rows";

    private static readonly HashSet<string> _forbidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "insert", "update", "delete", "merge", "upsert", "drop", "alter", "create", "truncate", "grant", "revoke", "copy", "call",
        "do", "execute", "exec", "prepare", "deallocate", "set", "reset", "lock", "vacuum", "analyze", "analyse", "comment", "refresh",
        "listen", "notify", "unlisten", "into", "returning", "begin", "commit", "rollback", "savepoint", "release", "declare",
        "fetch", "move", "close", "cluster", "reindex", "checkpoint", "discard", "load", "security", "owner", "import", "show",
        "tablesample", "only", "lateral", "with", "recursive",
    };

    private static readonly string[] _forbiddenPrefixes = ["pg_", "lo_", "dblink", "current_setting", "set_config", "txid_", "query_to_", "table_to_", "cursor_to_", "database_to_", "schema_to_", "xmlparse", "inet_", "has_", "version", "nextval", "setval", "currval", "lastval"];

    private static readonly HashSet<string> _locking = new(StringComparer.OrdinalIgnoreCase) { "update", "share", "no", "key" };

    private static readonly HashSet<string> _joinWords = new(StringComparer.OrdinalIgnoreCase) { "join", "left", "right", "inner", "outer", "full", "cross", "natural" };

    private static readonly HashSet<string> _clauseEnds = new(StringComparer.OrdinalIgnoreCase)
    {
        "where", "group", "having", "order", "limit", "offset", "union", "intersect", "except", "window", "on", "using", "fetch",
    };

    private enum Kind
    {
        Word,
        QuotedName,
        Text,
        Number,
        Symbol,
    }

    private sealed record Token(Kind Kind, string Value);

    /// <summary>The statement with its row limit injected, or why it is refused.</summary>
    public static ValidatedStatement Validate(string? statement, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var text = statement?.Trim() ?? string.Empty;
        while (text.EndsWith(';', StringComparison.Ordinal))
        {
            text = text[..^1].TrimEnd();
        }

        if (text.Length == 0)
        {
            return Refused("The statement is empty.");
        }

        if (Tokenise(text) is not { } tokens)
        {
            return Refused("The statement has a comment, dollar quoting or an unclosed string or name.");
        }

        // The trimmed statement is not empty, so it has a first token.
        if (tokens[0].Kind != Kind.Word || !tokens[0].Value.Equals("select", StringComparison.OrdinalIgnoreCase))
        {
            return Refused("The statement does not begin with SELECT.");
        }

        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Relation };
        if ((Problem(tokens, aliases, checkQualifiers: false) ?? Problem(tokens, aliases, checkQualifiers: true)) is { } problem)
        {
            return Refused(problem);
        }

        return new ValidatedStatement(string.Create(CultureInfo.InvariantCulture, $"SELECT * FROM ({text}) AS answer LIMIT {limit}"), null);
    }

    private static ValidatedStatement Refused(string problem) => new(null, problem);

    // The first pass reads the aliases, as a qualifier may come before the FROM clause that names it; the second checks.
    private static string? Problem(List<Token> tokens, HashSet<string> aliases, bool checkQualifiers)
    {
        var depth = 0;

        // The depth of each FROM clause being read; whether its next item starts at the next token; and whether each open
        // parenthesis opened a FROM item, a subquery whose alias follows its close.
        var fromDepths = new Stack<int>();
        var subqueries = new Stack<bool>();
        var itemStarts = false;
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            var next = index + 1 < tokens.Count ? tokens[index + 1] : null;
            if (token.Kind == Kind.Symbol)
            {
                switch (token.Value)
                {
                    case ";":
                        return "The statement is followed by another.";
                    case "(":
                        subqueries.Push(itemStarts);
                        itemStarts = false;
                        depth++;
                        break;
                    case ")":
                        depth--;
                        if (fromDepths.Count > 0 && fromDepths.Peek() > depth)
                        {
                            fromDepths.Pop();
                        }

                        if (subqueries.Count > 0 && subqueries.Pop())
                        {
                            AddAlias(tokens, index, aliases);
                        }

                        break;
                    case ",":
                        if (fromDepths.Count > 0 && fromDepths.Peek() == depth)
                        {
                            itemStarts = true;
                        }

                        break;
                    case ".":
                        // A name's qualifier must be the rows or an alias of them: never a schema or another relation.
                        if (index + 2 < tokens.Count && tokens[index + 2].Value == "(")
                        {
                            return "The statement calls a function of a schema.";
                        }

                        if (checkQualifiers && (tokens[index - 1].Kind is not (Kind.Word or Kind.QuotedName) || !aliases.Contains(tokens[index - 1].Value)))
                        {
                            return "The statement names another relation or schema.";
                        }

                        break;
                    default:
                        break;
                }

                continue;
            }

            if (itemStarts)
            {
                // A FROM item is the rows, or a subquery (its parenthesis is a symbol and handled above).
                if (token.Kind is Kind.Text or Kind.Number || !token.Value.Equals(Relation, StringComparison.OrdinalIgnoreCase) || next?.Value == ".")
                {
                    return "The statement reads something other than the dataset's rows.";
                }

                itemStarts = false;
                AddAlias(tokens, index, aliases);
                continue;
            }

            if (token.Kind is not Kind.Word)
            {
                continue;
            }

            var word = token.Value;
            if (_forbidden.Contains(word))
            {
                return $"The statement uses {word.ToUpperInvariant()}, which only reading allows nothing of.";
            }

            if (word.Equals("for", StringComparison.OrdinalIgnoreCase) && next is { Kind: Kind.Word } locking && _locking.Contains(locking.Value))
            {
                return "The statement locks rows.";
            }

            if (next?.Value == "(" && _forbiddenPrefixes.Any(prefix => word.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                return $"The statement calls {word}, a function of the system's.";
            }

            if (word.Equals("from", StringComparison.OrdinalIgnoreCase) && !IsExtractFrom(tokens, index))
            {
                fromDepths.Push(depth);
                itemStarts = true;
            }
            else if (word.Equals("join", StringComparison.OrdinalIgnoreCase))
            {
                itemStarts = true;
            }
            else if (_clauseEnds.Contains(word) && fromDepths.Count > 0 && fromDepths.Peek() == depth)
            {
                fromDepths.Pop();
            }
        }

        return depth != 0 ? "The statement's parentheses do not match." : itemStarts ? "The statement ends where a relation was expected." : null;
    }

    // The alias after a FROM item at the index, with or without AS, when there is one.
    private static void AddAlias(List<Token> tokens, int index, HashSet<string> aliases)
    {
        var next = index + 1 < tokens.Count ? tokens[index + 1] : null;
        if (next is { Kind: Kind.Word } keyword && keyword.Value.Equals("as", StringComparison.OrdinalIgnoreCase))
        {
            next = index + 2 < tokens.Count ? tokens[index + 2] : null;
        }

        if (next is { Kind: Kind.Word or Kind.QuotedName } alias && !_clauseEnds.Contains(alias.Value) && !IsJoinWord(alias.Value))
        {
            aliases.Add(alias.Value);
        }
    }

    private static bool IsJoinWord(string word) => _joinWords.Contains(word);

    // FROM inside EXTRACT(… FROM …), SUBSTRING(… FROM …), TRIM(… FROM …) or OVERLAY(… FROM …) is not a FROM clause.
    private static bool IsExtractFrom(List<Token> tokens, int at)
    {
        var depth = 0;
        for (var index = at - 1; index >= 0; index--)
        {
            switch (tokens[index].Value)
            {
                case ")":
                    depth++;
                    break;
                case "(" when depth == 0:
                    return tokens[index - 1].Value.ToUpperInvariant() is "EXTRACT" or "SUBSTRING" or "TRIM" or "OVERLAY" or "POSITION";
                case "(":
                    depth--;
                    break;
                default:
                    break;
            }
        }

        return false;
    }

    // The tokens of a statement; null for a comment, dollar quoting or an unclosed string or name.
    private static List<Token>? Tokenise(string text)
    {
        var tokens = new List<Token>();
        var at = 0;
        while (at < text.Length)
        {
            var character = text[at];
            if (char.IsWhiteSpace(character))
            {
                at++;
                continue;
            }

            if ((character == '-' && at + 1 < text.Length && text[at + 1] == '-') || (character == '/' && at + 1 < text.Length && text[at + 1] == '*') || character == '$')
            {
                return null;
            }

            if (character is '\'' or '"')
            {
                var value = new StringBuilder();
                var end = at + 1;
                var closed = false;
                while (end < text.Length)
                {
                    if (text[end] == character)
                    {
                        if (end + 1 < text.Length && text[end + 1] == character)
                        {
                            value.Append(character);
                            end += 2;
                            continue;
                        }

                        closed = true;
                        break;
                    }

                    // A backslash escape (an E'' string) is refused rather than read.
                    if (text[end] == '\\' && character == '\'')
                    {
                        return null;
                    }

                    value.Append(text[end]);
                    end++;
                }

                if (!closed)
                {
                    return null;
                }

                // E'…' and U&'…' strings change how a string is read; they are refused.
                if (character == '\'' && tokens.Count > 0 && tokens[^1].Kind == Kind.Word && !char.IsWhiteSpace(text[at - 1]))
                {
                    return null;
                }

                tokens.Add(new Token(character == '\'' ? Kind.Text : Kind.QuotedName, value.ToString()));
                at = end + 1;
                continue;
            }

            if (char.IsLetter(character) || character == '_')
            {
                var end = at;
                while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
                {
                    end++;
                }

                tokens.Add(new Token(Kind.Word, text[at..end]));
                at = end;
                continue;
            }

            if (char.IsDigit(character))
            {
                var end = at;
                while (end < text.Length && (char.IsDigit(text[end]) || text[end] == '.' || text[end] is 'e' or 'E'))
                {
                    end++;
                }

                tokens.Add(new Token(Kind.Number, text[at..end]));
                at = end;
                continue;
            }

            tokens.Add(new Token(Kind.Symbol, character.ToString()));
            at++;
        }

        return tokens;
    }
}
