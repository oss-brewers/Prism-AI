using System.Collections.Frozen;
using System.Text.Json;
using System.Text.RegularExpressions;
using Fluid;
using Fluid.Values;

namespace PrismRag.AI.Canvas;

/// <summary>A template could not be parsed or rendered.</summary>
public sealed class TemplateException : Exception
{
    /// <summary>The template's syntax is wrong.</summary>
    public const string SyntaxCode = "template.syntax";

    /// <summary>The template uses a tag that is not allowed.</summary>
    public const string DisallowedCode = "template.disallowed";

    /// <summary>The template rendered more than it may.</summary>
    public const string OutputLimitCode = "template.output_limit";

    /// <summary>The template ran longer, or took more steps, than it may.</summary>
    public const string TimeLimitCode = "template.time_limit";

    /// <summary>Creates the exception.</summary>
    public TemplateException()
        : this(SyntaxCode, "The template cannot be rendered.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public TemplateException(string message)
        : this(SyntaxCode, message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public TemplateException(string message, Exception innerException)
        : base(message, innerException) => Code = SyntaxCode;

    /// <summary>Creates the exception with its code.</summary>
    public TemplateException(string code, string message, Exception? innerException = null)
        : base(message, innerException) => Code = code;

    /// <summary>One of the codes of this class.</summary>
    public string Code { get; }
}

/// <summary>How far a template may go.</summary>
/// <param name="MaximumOutputCharacters">The most characters it may render.</param>
/// <param name="MaximumSteps">The most statements it may execute.</param>
/// <param name="Timeout">The longest it may render for.</param>
public sealed record TemplateLimits(int MaximumOutputCharacters = TemplateLimits.DefaultOutputCharacters, int MaximumSteps = TemplateLimits.DefaultSteps, TimeSpan? Timeout = null)
{
    /// <summary>The default output cap: 256 Ki characters.</summary>
    public const int DefaultOutputCharacters = 256 * 1024;

    /// <summary>The default step cap.</summary>
    public const int DefaultSteps = 100_000;

    /// <summary>The default time limit.</summary>
    public static TimeSpan DefaultTimeout { get; } = TimeSpan.FromSeconds(2);

    /// <summary>The time limit in force.</summary>
    public TimeSpan EffectiveTimeout => Timeout ?? DefaultTimeout;
}

/// <summary>
/// Renders the Liquid-compatible templates of prompt and message fields (design document 04, section 4) in a sandbox:
/// the model is plain JSON, so no host object can be reached; only the filters of <see cref="AllowedFilters"/> exist; the
/// tags that read files (<c>include</c>, <c>render</c>) are refused; output, steps and time are capped. A value is
/// rendered as text and never parsed again, so a template in a variable's value is inert.
/// </summary>
public sealed partial class TemplateRenderer
{
    // In this order: the parser is made without the disallowed tags.
    private static readonly FrozenSet<string> _disallowedTags = new[] { "include", "render", "layout", "section", "renderbody" }.ToFrozenSet(StringComparer.Ordinal);
    private static readonly FluidParser _parser = CreateParser();

    private readonly TemplateLimits _limits;
    private readonly TemplateOptions _options;

    /// <summary>Creates a renderer.</summary>
    public TemplateRenderer(TemplateLimits? limits = null)
    {
        _limits = limits ?? new TemplateLimits();
        var defaults = new TemplateOptionsBuilder().Build().Filters;
        var builder = new TemplateOptionsBuilder()
            .ClearFilters()
            .WithStrictFilters(true)
            .WithMaxSteps(_limits.MaximumSteps)
            .WithMaxOutputSize(_limits.MaximumOutputCharacters)
            .WithMaxRecursion(32)
            .WithMaxCollectionSize(MaximumCollectionSize)
            .WithCultureInfo(System.Globalization.CultureInfo.InvariantCulture)
            .WithTimeZone(TimeZoneInfo.Utc);
        foreach (var name in AllowedFilters)
        {
            if (defaults.TryGetValue(name, out var filter))
            {
                builder.AddFilter(name, filter);
            }
        }

        _options = builder.Build();
    }

    /// <summary>The filters a template may use: text, list and number filters that compute and reach nothing outside.</summary>
    public static IReadOnlySet<string> AllowedFilters { get; } = new[]
    {
        "append", "prepend", "capitalize", "downcase", "upcase", "strip", "lstrip", "rstrip", "strip_newlines", "strip_html", "newline_to_br",
        "escape", "escape_once", "url_encode", "url_decode", "truncate", "truncatewords", "replace", "replace_first", "replace_last",
        "remove", "remove_first", "remove_last", "split", "slice", "size", "default", "join", "first", "last", "map", "reverse", "sort",
        "sort_natural", "uniq", "compact", "concat", "where", "sum", "plus", "minus", "times", "divided_by", "modulo", "round", "ceil", "floor",
        "abs", "at_least", "at_most", "date", "json", "base64_encode", "base64_decode", "base64_url_safe_encode", "base64_url_safe_decode",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The faults of a template's syntax; none when it parses.</summary>
    public static IReadOnlyList<string> Check(string template)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (DisallowedTag(template) is { } tag)
        {
            return [$"The tag '{tag}' is not allowed in a template."];
        }

        if (!_parser.TryParse(template, out _, out var error))
        {
            return [error ?? "The template's syntax is wrong."];
        }

        return [.. ReferenceParser.Parse(template).Filters.Where(name => !AllowedFilters.Contains(name)).Distinct(StringComparer.Ordinal)
            .Select(name => $"The filter '{name}' is not allowed in a template.")];
    }

    /// <summary>Renders a template with the values of its roots.</summary>
    /// <param name="template">The template.</param>
    /// <param name="model">The value of each root the template reads, such as <c>sys</c> or a node id.</param>
    /// <param name="cancellationToken">Cancels the rendering.</param>
    /// <exception cref="TemplateException">The template is malformed, uses a tag that is not allowed, or goes past a limit.</exception>
    public async ValueTask<string> RenderAsync(string template, IReadOnlyDictionary<string, JsonElement> model, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(model);
        if (DisallowedTag(template) is { } tag)
        {
            throw new TemplateException(TemplateException.DisallowedCode, $"The tag '{tag}' is not allowed in a template.");
        }

        if (!_parser.TryParse(template, out var parsed, out var error))
        {
            throw new TemplateException(TemplateException.SyntaxCode, $"The template's syntax is wrong: {error}");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_limits.EffectiveTimeout);
        var context = new TemplateContext(_options) { CancellationToken = timeout.Token };
        foreach (var (name, value) in model)
        {
            context.SetValue(name, FluidValue.Create(Plain(value), _options));
        }

        try
        {
            using var writer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            await parsed.RenderAsync(writer, context, NullEncoder.Default, isolateContext: false).ConfigureAwait(false);
            return writer.ToString();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TemplateException(TemplateException.TimeLimitCode, $"The template ran longer than {_limits.EffectiveTimeout.TotalMilliseconds} ms.");
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains("output", StringComparison.OrdinalIgnoreCase))
        {
            throw new TemplateException(TemplateException.OutputLimitCode, $"The template rendered more than {_limits.MaximumOutputCharacters} characters.", exception);
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains("step", StringComparison.OrdinalIgnoreCase))
        {
            throw new TemplateException(TemplateException.TimeLimitCode, $"The template took more than {_limits.MaximumSteps} steps.", exception);
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains("collection size", StringComparison.OrdinalIgnoreCase))
        {
            throw new TemplateException(TemplateException.TimeLimitCode, $"The template made a list of more than {MaximumCollectionSize} items.", exception);
        }
        catch (FluidException exception) when (exception.Message.Contains("filter", StringComparison.OrdinalIgnoreCase))
        {
            throw new TemplateException(TemplateException.DisallowedCode, $"The template uses a filter that is not allowed: {exception.Message}", exception);
        }
        catch (FluidException exception)
        {
            throw new TemplateException(TemplateException.SyntaxCode, $"The template cannot be rendered: {exception.Message}", exception);
        }
    }

    /// <summary>The most items a template may put in one list, such as a range.</summary>
    public const int MaximumCollectionSize = 100_000;

    /// <summary>A JSON value as the plain values a template reads: dictionaries, lists, text, numbers, booleans and null.</summary>
    internal static object? Plain(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().GroupBy(property => property.Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => Plain(group.Last().Value), StringComparer.Ordinal),
        JsonValueKind.Array => value.EnumerateArray().Select(Plain).ToList(),
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.TryGetInt64(out var whole) ? whole : value.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    private static string? DisallowedTag(string template)
    {
        foreach (Match match in TagPattern().Matches(template))
        {
            var name = match.Groups["name"].Value;
            if (_disallowedTags.Contains(name))
            {
                return name;
            }
        }

        return null;
    }

    private static FluidParser CreateParser()
    {
        var parser = new FluidParser(new FluidParserOptions { AllowFunctions = false });
        foreach (var tag in _disallowedTags)
        {
            parser.RegisteredTags.Remove(tag);
        }

        return parser;
    }

    [GeneratedRegex(@"\{%-?\s*(?<name>[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TagPattern();
}
