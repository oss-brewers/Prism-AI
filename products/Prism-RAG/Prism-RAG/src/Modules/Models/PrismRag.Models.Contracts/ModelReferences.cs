using System.Diagnostics.CodeAnalysis;
using PrismRag.Abstractions.Models;

namespace PrismRag.Models.Contracts;

/// <summary>
/// A model of a provider instance, written <c>model@instance@provider</c>, such as <c>gpt-4o@main@openai</c>. The
/// instance and the provider never hold an <c>@</c>; the model may hold <c>@</c> and <c>/</c>, so a reference is
/// split from the right.
/// </summary>
/// <param name="Model">The name the provider knows the model by.</param>
/// <param name="Instance">The name of the provider instance in its workspace.</param>
/// <param name="Provider">The id of the provider, such as <c>openai</c>.</param>
public readonly record struct ModelRef(string Model, string Instance, string Provider)
{
    /// <summary>
    /// The provider part of a model group's reference (FR-MOD-013): a group is written <c>name@workspace@group</c>, so
    /// that it is accepted wherever a model reference is. No provider plugin may take this id.
    /// </summary>
    public const string GroupProvider = "group";

    /// <summary>The instance part of a model group's reference: a group belongs to the workspace, not to an instance.</summary>
    public const string GroupInstance = "workspace";

    private const char Separator = '@';

    /// <summary>True when the reference names a model group of the workspace rather than a model of an instance.</summary>
    public bool IsGroup => Provider == GroupProvider && Instance == GroupInstance;

    /// <summary>The reference of the workspace's model group of the name given, <c>name@workspace@group</c>.</summary>
    public static ModelRef ForGroup(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new ModelRef(name, GroupInstance, GroupProvider);
    }

    /// <summary>Reads a reference, and fails when it is not of the form <c>model@instance@provider</c>.</summary>
    /// <exception cref="FormatException">The text is not a model reference.</exception>
    public static ModelRef Parse(string text) =>
        TryParse(text, out var reference)
            ? reference
            : throw new FormatException($"'{text}' is not a model reference. Write it as model@instance@provider, such as gpt-4o@main@openai.");

    /// <summary>Reads a reference of the form <c>model@instance@provider</c>.</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out ModelRef reference)
    {
        reference = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var providerAt = text.LastIndexOf(Separator, StringComparison.Ordinal);
        if (providerAt <= 0)
        {
            return false;
        }

        var instanceAt = text.LastIndexOf(Separator, providerAt - 1, StringComparison.Ordinal);
        if (instanceAt <= 0)
        {
            return false;
        }

        var model = text[..instanceAt];
        var instance = text[(instanceAt + 1)..providerAt];
        var provider = text[(providerAt + 1)..];
        if (!IsPart(model) || !IsPart(instance) || !IsPart(provider))
        {
            return false;
        }

        reference = new ModelRef(model, instance, provider);
        return true;
    }

    /// <summary>The reference as it is written, <c>model@instance@provider</c>.</summary>
    public override string ToString() => $"{Model}{Separator}{Instance}{Separator}{Provider}";

    private static bool IsPart(string part) => part.Length > 0 && part.Trim().Length == part.Length;
}

/// <summary>What a model is used for, so that its use is metered against a feature and a resource.</summary>
/// <param name="Feature">The feature, such as <c>chat</c>, <c>ingestion.embed</c> or <c>enrichment.keywords</c>.</param>
/// <param name="ResourceId">The resource the use belongs to, such as a dataset or an assistant, if any.</param>
public sealed record ModelUse(string Feature, string? ResourceId = null)
{
    /// <summary>
    /// What the use needs beyond the kind of client asked for, such as <see cref="ModelCapabilities.Vision"/> for a chat
    /// with images. A model without it is refused (design document 04, section 2.2), and a use that needs vision and
    /// names no model takes the workspace's default vision model.
    /// </summary>
    public ModelCapabilities Requires { get; init; }

    /// <summary>
    /// How the use waits for a provider's rate limit: an interactive use, such as a chat, fails fast with a time to try
    /// again; a background use, such as ingestion or compilation, waits its turn (design document 04, section 2.1).
    /// </summary>
    public ModelLane Lane { get; init; }
}

/// <summary>How a model use waits when its provider instance is at its rate limit.</summary>
public enum ModelLane
{
    /// <summary>Someone is waiting for the answer: fail fast beyond a short wait, saying when to try again.</summary>
    Interactive = 0,

    /// <summary>Work in the background: wait for the budget, behind interactive uses.</summary>
    Background = 1,
}
