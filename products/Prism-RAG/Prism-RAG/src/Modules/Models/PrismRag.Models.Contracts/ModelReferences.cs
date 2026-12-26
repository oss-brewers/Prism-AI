using System.Diagnostics.CodeAnalysis;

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
