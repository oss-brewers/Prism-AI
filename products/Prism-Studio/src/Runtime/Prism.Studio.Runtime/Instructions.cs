using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Prism.Studio.Runtime;

/// <summary>The references of an instructions template (L03, section 2): <c>{{sys.query}}</c>, <c>{{conv.name}}</c> and <c>{{env.NAME}}</c>,
/// in the order they first appear.</summary>
public sealed partial record InstructionsTemplate(string Text, IReadOnlyList<string> References)
{
    [GeneratedRegex(@"\{\{\s*((?:sys|conv|env)(?:\.[A-Za-z_][A-Za-z0-9_-]*)+)\s*\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex Reference();

    /// <summary>The template of a text.</summary>
    public static InstructionsTemplate Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new InstructionsTemplate(text, [.. Reference().Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal)]);
    }
}

/// <summary>Where the values of a run's references come from.</summary>
public interface IInstructionValues
{
    /// <summary>The values a run's request gives, by reference; a reference without a value is left out.</summary>
    ValueTask<IReadOnlyDictionary<string, string>> ResolveAsync(IReadOnlyList<string> references, IEnumerable<ChatMessage> request, CancellationToken ct);
}

/// <summary>The values a run's request alone gives: <c>sys.query</c>, the user's last message. Conversation variables (T3) and the workspace's
/// environment (T6) add theirs.</summary>
public sealed class InstructionValues : IInstructionValues
{
    /// <summary>The values from the request alone.</summary>
    public static IInstructionValues FromRequest { get; } = new InstructionValues();

    /// <inheritdoc />
    public ValueTask<IReadOnlyDictionary<string, string>> ResolveAsync(IReadOnlyList<string> references, IEnumerable<ChatMessage> request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(references);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (references.Contains("sys.query") && request.LastOrDefault(m => m.Role == ChatRole.User)?.Text is { Length: > 0 } query)
        {
            values["sys.query"] = query;
        }

        return ValueTask.FromResult<IReadOnlyDictionary<string, string>>(values);
    }
}

/// <summary>Binds the references of an agent's instructions for each step (L05, section 3.1). Prism-Agents gives a provider's context to the
/// model as data after the history, never as instructions (its SEC-3), so the instructions keep their references and this provider supplies
/// their values as that data.</summary>
public sealed class InstructionsContextProvider(InstructionsTemplate template, IInstructionValues values) : AIContextProvider
{
    /// <summary>The provider's key among an agent's providers.</summary>
    public const string Key = "studio.instructions";

    /// <summary>The template whose references it binds.</summary>
    public InstructionsTemplate Template { get; } = template ?? throw new ArgumentNullException(nameof(template));

    /// <inheritdoc />
    public override IReadOnlyList<string> StateKeys => [Key];

    /// <inheritdoc />
    protected override async ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var bound = await values.ResolveAsync(Template.References, context.AIContext.Messages ?? [], cancellationToken);
        if (bound.Count == 0)
        {
            return new AIContext();
        }

        var text = new StringBuilder("The values of the references in your instructions:");
        foreach (var reference in Template.References.Where(bound.ContainsKey))
        {
            text.Append('\n').Append("{{").Append(reference).Append("}} = ").Append(bound[reference]);
        }

        return new AIContext { Messages = [new ChatMessage(ChatRole.User, text.ToString())] };
    }
}
