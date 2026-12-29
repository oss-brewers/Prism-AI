using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.References;

/// <summary>A rule (L03, section 2.5): a structure, never text. A group combines rules with <c>all</c> or <c>any</c>; a leaf compares a value,
/// usually a reference, with another by an operator.</summary>
public abstract record Rule;

/// <summary>Rules combined: every one holds (<c>all</c>), or at least one does (<c>any</c>).</summary>
/// <param name="All">True for <c>all</c>, false for <c>any</c>.</param>
/// <param name="Rules">The rules.</param>
public sealed record RuleGroup(bool All, IReadOnlyList<Rule> Rules) : Rule;

/// <summary>One comparison.</summary>
/// <param name="Left">The value compared: a reference such as <c>{{triage.queue}}</c>, or a literal.</param>
/// <param name="Operator">One of <see cref="RuleOperators.All"/>.</param>
/// <param name="Right">The value compared with; none for <c>is_empty</c> and <c>is_not_empty</c>.</param>
/// <param name="IgnoreCase">True when text compares without regard to case.</param>
public sealed record RuleLeaf(JsonElement Left, string Operator, JsonElement? Right, bool IgnoreCase = false) : Rule;

/// <summary>A fault of a rule, at its place in the rule.</summary>
/// <param name="Pointer">A JSON Pointer into the rule.</param>
/// <param name="Message">What is wrong.</param>
public sealed record RuleProblem(string Pointer, string Message);

/// <summary>The operators of a rule, and what each takes (L03, section 2.5).</summary>
public static class RuleOperators
{
    /// <summary>Every operator.</summary>
    public static IReadOnlySet<string> All { get; } = FrozenSet.Create(StringComparer.Ordinal,
        "equals", "not_equals", "gt", "gte", "lt", "lte", "contains", "not_contains", "starts_with", "ends_with", "matches", "in", "not_in",
        "is_empty", "is_not_empty");

    /// <summary>The operators that take no right value.</summary>
    public static IReadOnlySet<string> Unary { get; } = FrozenSet.Create(StringComparer.Ordinal, "is_empty", "is_not_empty");

    /// <summary>The types the left value may have, by operator; absent for any.</summary>
    internal static IReadOnlyDictionary<string, string[]> LeftTypes { get; } = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["gt"] = [NodeValueTypes.Number, NodeValueTypes.String],
        ["gte"] = [NodeValueTypes.Number, NodeValueTypes.String],
        ["lt"] = [NodeValueTypes.Number, NodeValueTypes.String],
        ["lte"] = [NodeValueTypes.Number, NodeValueTypes.String],
        ["contains"] = [NodeValueTypes.String, NodeValueTypes.Array],
        ["not_contains"] = [NodeValueTypes.String, NodeValueTypes.Array],
        ["starts_with"] = [NodeValueTypes.String],
        ["ends_with"] = [NodeValueTypes.String],
        ["matches"] = [NodeValueTypes.String],
    }.ToFrozenDictionary(StringComparer.Ordinal);
}

/// <summary>Reads a rule from its JSON, and checks it: the operator table, a nesting of at most 4, at most 50 leaves, a <c>matches</c> pattern
/// that compiles, and operands of the types their operator takes (T5.4; <c>CNV-409</c>).</summary>
public static class RuleChecker
{
    /// <summary>The deepest a rule's groups may nest.</summary>
    public const int MaximumNesting = 4;

    /// <summary>The most leaves a rule may have.</summary>
    public const int MaximumLeaves = 50;

    /// <summary>The time a <c>matches</c> pattern may take, at validation and when evaluated.</summary>
    public static TimeSpan PatternTimeLimit { get; } = TimeSpan.FromMilliseconds(100);

    /// <summary>The faults of a rule; empty when it is well formed.</summary>
    /// <param name="rule">The rule's JSON.</param>
    /// <param name="typeOf">The type of a reference, or <c>any</c> when it is not known; null to check no reference's type.</param>
    public static IReadOnlyList<RuleProblem> Check(JsonElement rule, Func<VariableReference, string>? typeOf = null)
    {
        var problems = new List<RuleProblem>();
        var leaves = 0;
        Walk(rule, string.Empty, depth: 0, problems, ref leaves, typeOf);
        if (leaves > MaximumLeaves)
        {
            problems.Add(new RuleProblem(string.Empty, string.Format(CultureInfo.InvariantCulture, "A rule has at most {0} leaves; this one has {1}.", MaximumLeaves, leaves)));
        }

        return problems;
    }

    /// <summary>The rule a JSON value holds, or null when it is not well formed (<see cref="Check"/> says why).</summary>
    public static Rule? Read(JsonElement rule) => Check(rule).Count == 0 ? Build(rule) : null;

    private static Rule Build(JsonElement rule)
    {
        if (rule.TryGetProperty("all", out var all))
        {
            return new RuleGroup(true, [.. all.EnumerateArray().Select(Build)]);
        }

        if (rule.TryGetProperty("any", out var any))
        {
            return new RuleGroup(false, [.. any.EnumerateArray().Select(Build)]);
        }

        JsonElement? right = rule.TryGetProperty("right", out var r) ? r.Clone() : null;
        var ignoreCase = rule.TryGetProperty("ignoreCase", out var i) && i.ValueKind == JsonValueKind.True;
        return new RuleLeaf(rule.GetProperty("left").Clone(), rule.GetProperty("operator").GetString()!, right, ignoreCase);
    }

    private static void Walk(JsonElement rule, string pointer, int depth, List<RuleProblem> problems, ref int leaves, Func<VariableReference, string>? typeOf)
    {
        if (rule.ValueKind != JsonValueKind.Object)
        {
            problems.Add(new RuleProblem(pointer, "A rule is an object: a group with all or any, or a leaf with left and operator."));
            return;
        }

        var hasAll = rule.TryGetProperty("all", out var all);
        var hasAny = rule.TryGetProperty("any", out var any);
        if (hasAll || hasAny)
        {
            var name = hasAll ? "all" : "any";
            var items = hasAll ? all : any;
            if (hasAll && hasAny)
            {
                problems.Add(new RuleProblem(pointer, "A group has all or any, not both."));
                return;
            }

            if (depth >= MaximumNesting)
            {
                problems.Add(new RuleProblem(pointer, string.Format(CultureInfo.InvariantCulture, "Groups nest at most {0} deep.", MaximumNesting)));
                return;
            }

            if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0)
            {
                problems.Add(new RuleProblem($"{pointer}/{name}", "A group holds at least one rule."));
                return;
            }

            var index = 0;
            foreach (var child in items.EnumerateArray())
            {
                Walk(child, string.Create(CultureInfo.InvariantCulture, $"{pointer}/{name}/{index++}"), depth + 1, problems, ref leaves, typeOf);
            }

            return;
        }

        leaves++;
        Leaf(rule, pointer, problems, typeOf);
    }

    private static void Leaf(JsonElement rule, string pointer, List<RuleProblem> problems, Func<VariableReference, string>? typeOf)
    {
        if (!rule.TryGetProperty("left", out var left))
        {
            problems.Add(new RuleProblem(pointer, "A leaf has a left value."));
            return;
        }

        if (!rule.TryGetProperty("operator", out var op) || op.ValueKind != JsonValueKind.String || !RuleOperators.All.Contains(op.GetString()!))
        {
            problems.Add(new RuleProblem($"{pointer}/operator", "The operator is one of " + string.Join(", ", RuleOperators.All.Order(StringComparer.Ordinal)) + "."));
            return;
        }

        var name = op.GetString()!;
        var hasRight = rule.TryGetProperty("right", out var right) && right.ValueKind != JsonValueKind.Null;
        if (RuleOperators.Unary.Contains(name) == hasRight)
        {
            problems.Add(new RuleProblem($"{pointer}/right", hasRight ? $"'{name}' takes no right value." : $"'{name}' compares with a right value."));
            return;
        }

        if (rule.TryGetProperty("ignoreCase", out var ignore) && ignore.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            problems.Add(new RuleProblem($"{pointer}/ignoreCase", "ignoreCase is true or false."));
        }

        var leftType = TypeOf(left, typeOf);
        if (RuleOperators.LeftTypes.TryGetValue(name, out var allowed) && leftType != NodeValueTypes.Any && !allowed.Contains(leftType))
        {
            problems.Add(new RuleProblem($"{pointer}/left", $"'{name}' compares {string.Join(" or ", allowed)}; the left value is {leftType}."));
        }

        if (!hasRight)
        {
            return;
        }

        var rightType = TypeOf(right, typeOf);
        if (name is "in" or "not_in" && rightType != NodeValueTypes.Any && rightType != NodeValueTypes.Array)
        {
            problems.Add(new RuleProblem($"{pointer}/right", $"'{name}' looks in an array; the right value is {rightType}."));
        }
        else if (name is "starts_with" or "ends_with" or "matches" && rightType != NodeValueTypes.Any && rightType != NodeValueTypes.String)
        {
            problems.Add(new RuleProblem($"{pointer}/right", $"'{name}' takes text on the right; it is {rightType}."));
        }
        else if (name is "gt" or "gte" or "lt" or "lte" or "equals" or "not_equals" && !Comparable(leftType, rightType))
        {
            problems.Add(new RuleProblem($"{pointer}/right", $"'{name}' compares values of one type; they are {leftType} and {rightType}."));
        }

        if (name == "matches" && right.ValueKind == JsonValueKind.String && ReferenceParser.Parse(right.GetString()!).References.Count == 0)
        {
            try
            {
                _ = new Regex(right.GetString()!, RegexOptions.CultureInvariant, PatternTimeLimit);
            }
            catch (ArgumentException exception)
            {
                problems.Add(new RuleProblem($"{pointer}/right", $"The pattern does not compile: {exception.Message}"));
            }
        }
    }

    // Two types compare when either is unknown, they are the same, or one is text a number or boolean is read from.
    private static bool Comparable(string left, string right) =>
        left == NodeValueTypes.Any || right == NodeValueTypes.Any || left == right ||
        (left == NodeValueTypes.String && right is NodeValueTypes.Number or NodeValueTypes.Boolean) ||
        (right == NodeValueTypes.String && left is NodeValueTypes.Number or NodeValueTypes.Boolean);

    // The type of an operand: a whole reference's, as typeOf says; a template is text; a literal by its JSON kind.
    internal static string TypeOf(JsonElement value, Func<VariableReference, string>? typeOf)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            var parsed = ReferenceParser.Parse(value.GetString()!);
            if (parsed.Whole is { } whole)
            {
                return typeOf?.Invoke(whole) ?? NodeValueTypes.Any;
            }

            return NodeValueTypes.String;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number => NodeValueTypes.Number,
            JsonValueKind.True or JsonValueKind.False => NodeValueTypes.Boolean,
            JsonValueKind.Object => NodeValueTypes.Object,
            JsonValueKind.Array => NodeValueTypes.Array,
            _ => NodeValueTypes.Any,
        };
    }
}

/// <summary>Evaluates a rule over resolved values (T5.4). It replaces the text conditions of the moved <c>ConditionEvaluator</c> and keeps its
/// comparison semantics (<see cref="RuleComparisons"/>). A <c>matches</c> pattern that runs past its time limit does not match.</summary>
public static class RuleEvaluator
{
    /// <summary>Whether a rule holds.</summary>
    /// <param name="rule">The rule.</param>
    /// <param name="resolve">The value of an operand: a reference's value, a template rendered, a literal itself.</param>
    public static bool Evaluate(Rule rule, Func<JsonElement, JsonElement> resolve)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(resolve);
        return rule switch
        {
            RuleGroup { All: true } group => group.Rules.All(r => Evaluate(r, resolve)),
            RuleGroup group => group.Rules.Any(r => Evaluate(r, resolve)),
            RuleLeaf leaf => Compare(resolve(leaf.Left), leaf.Operator, leaf.Right is { } right ? resolve(right) : default, leaf.IgnoreCase),
            _ => throw new ArgumentException($"The rule {rule.GetType().Name} is not known.", nameof(rule)),
        };
    }

    /// <summary>Whether one comparison of two resolved values holds.</summary>
    public static bool Compare(JsonElement left, string op, JsonElement right, bool ignoreCase = false)
    {
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return op switch
        {
            "is_empty" => RuleComparisons.IsEmpty(left),
            "is_not_empty" => !RuleComparisons.IsEmpty(left),
            "equals" => RuleComparisons.AreEqual(left, right, comparison),
            "not_equals" => !RuleComparisons.AreEqual(left, right, comparison),
            "gt" => RuleComparisons.Compare(left, right, comparison) is > 0,
            "gte" => RuleComparisons.Compare(left, right, comparison) is >= 0,
            "lt" => RuleComparisons.Compare(left, right, comparison) is < 0,
            "lte" => RuleComparisons.Compare(left, right, comparison) is <= 0,
            "contains" => RuleComparisons.Contains(left, right, comparison),
            "not_contains" => !RuleComparisons.Contains(left, right, comparison),
            "starts_with" => RuleComparisons.Edge(left, right, first: true, comparison),
            "ends_with" => RuleComparisons.Edge(left, right, first: false, comparison),
            "in" => RuleComparisons.In(left, right, comparison),
            "not_in" => !RuleComparisons.In(left, right, comparison),
            "matches" => Matches(left, right, ignoreCase),
            _ => throw new ArgumentOutOfRangeException(nameof(op), op, "The operator is not known."),
        };
    }

    private static bool Matches(JsonElement left, JsonElement right, bool ignoreCase)
    {
        if (RuleComparisons.Text(left) is not { } text || right.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        try
        {
            var options = RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
            return Regex.IsMatch(text, right.GetString()!, options, RuleChecker.PatternTimeLimit);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
