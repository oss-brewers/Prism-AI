using System.Collections.Frozen;
using System.Text.Json;
using System.Text.RegularExpressions;
using Fluid;
using Fluid.Values;

namespace Prism.Studio.Canvas.References;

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

    /// <summary>The default step cap: 10,000 iterations and statements (L03, section 2.5).</summary>
    public const int DefaultSteps = 10_000;

    /// <summary>The default time limit.</summary>
    public static TimeSpan DefaultTimeout { get; } = TimeSpan.FromSeconds(2);

    /// <summary>The time limit in force.</summary>
    public TimeSpan EffectiveTimeout => Timeout ?? DefaultTimeout;
}

/// <summary>The filters a template may use (the moved list): text, list and number filters that compute and reach nothing outside. The
/// reference parser refuses any other, and so does the renderer.</summary>
public static class TemplateFilters
{
    /// <summary>The filters.</summary>
    public static IReadOnlySet<string> Allowed { get; } = new[]
    {
        "append", "prepend", "capitalize", "downcase", "upcase", "strip", "lstrip", "rstrip", "strip_newlines", "strip_html", "newline_to_br",
        "escape", "escape_once", "url_encode", "url_decode", "truncate", "truncatewords", "replace", "replace_first", "replace_last",
        "remove", "remove_first", "remove_last", "split", "slice", "size", "default", "join", "first", "last", "map", "reverse", "sort",
        "sort_natural", "uniq", "compact", "concat", "where", "sum", "plus", "minus", "times", "divided_by", "modulo", "round", "ceil", "floor",
        "abs", "at_least", "at_most", "date", "json", "base64_encode", "base64_decode", "base64_url_safe_encode", "base64_url_safe_decode",
    }.ToFrozenSet(StringComparer.Ordinal);
}

/// <summary>
/// Renders the templates of instructions, messages and prompts (moved; L03, section 2.5) in a sandbox: the model is plain JSON, so no host
/// object can be reached; only the filters of <see cref="TemplateFilters.Allowed"/> exist; the tags are <c>if</c>, <c>unless</c>,
/// <c>for</c> and <c>case</c> with their parts (and <c>raw</c> and <c>comment</c>, which render nothing of their own), so that nothing is
/// included, rendered from elsewhere, assigned or captured; at most 10,000 steps and 256 KB of output. A value is rendered as text and never
/// parsed again, so a template in a variable's value is inert. A secret environment entry is never in a model built by
/// <see cref="TemplateModel"/>.
/// </summary>
public sealed partial class TemplateRenderer
{
    private static readonly FrozenSet<string> _allowedTags = new[]
    {
        "if", "elsif", "else", "endif", "unless", "endunless", "for", "endfor", "break", "continue", "case", "when", "endcase",
        "raw", "endraw", "comment", "endcomment",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FluidParser _parser = new(new FluidParserOptions { AllowFunctions = false });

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
        foreach (var name in TemplateFilters.Allowed)
        {
            if (defaults.TryGetValue(name, out var filter))
            {
                builder.AddFilter(name, filter);
            }
        }

        _options = builder.Build();
    }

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

        return [.. ReferenceParser.Parse(template).Filters.Where(name => !TemplateFilters.Allowed.Contains(name)).Distinct(StringComparer.Ordinal)
            .Select(name => $"The filter '{name}' is not allowed in a template.")];
    }

    /// <summary>Renders a template with a model built so that no secret is in it.</summary>
    /// <exception cref="TemplateException">The template is malformed, uses a tag that is not allowed, or goes past a limit.</exception>
    public ValueTask<string> RenderAsync(string template, TemplateModel model, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(model);
        return RenderAsync(template, model.Roots, cancellationToken);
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

    // The first tag that is not one a template may use, or null. A tag inside raw is text, which the parser keeps as text.
    private static string? DisallowedTag(string template)
    {
        var raw = false;
        foreach (Match match in TagPattern().Matches(template))
        {
            var name = match.Groups["name"].Value;
            if (raw)
            {
                raw = name != "endraw";
                continue;
            }

            if (!_allowedTags.Contains(name))
            {
                return name;
            }

            raw = name == "raw";
        }

        return null;
    }

    [GeneratedRegex(@"\{%-?\s*(?<name>[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TagPattern();
}
