using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace PrismRag.Templates.Contracts;

/// <summary>
/// A reference to a template (L04, section 4): <c>name</c> (the current published version), <c>name@3</c> (a version),
/// <c>name@sha256:&lt;hash&gt;</c> (pinned by identity), or <c>builtin/name@1</c> (a built-in template, always with its
/// version). Names are of the form of <see cref="NamePattern"/>.
/// </summary>
/// <param name="Name">The template's name, without the <c>builtin/</c> prefix.</param>
/// <param name="IsBuiltIn">Whether it names a built-in template.</param>
/// <param name="Version">The version's number, when it names one.</param>
/// <param name="Identity">The identity (lower-case hexadecimal SHA-256), when it is pinned by identity.</param>
public readonly record struct TemplateReference(string Name, bool IsBuiltIn, int? Version, string? Identity)
{
    /// <summary>The prefix of a built-in template's reference.</summary>
    public const string BuiltInPrefix = "builtin/";

    /// <summary>The rule a name follows: lower case, digits, dots, hyphens and underscores, starting with a letter.</summary>
    public const string NamePattern = "^[a-z][a-z0-9._-]{0,99}$";

    /// <summary>Whether it is pinned to one version, by number or identity.</summary>
    public bool IsPinned => Version is not null || Identity is not null;

    /// <summary>Reads a reference.</summary>
    /// <param name="text">The reference.</param>
    /// <exception cref="FormatException">It is not a reference.</exception>
    public static TemplateReference Parse(string text) =>
        TryParse(text, out var reference) ? reference : throw new FormatException($"'{text}' is not a template reference: name, name@3, name@sha256:<hash> or builtin/name@1.");

    /// <summary>Reads a reference.</summary>
    /// <param name="text">The reference.</param>
    /// <param name="reference">The reference, when the text is one.</param>
    public static bool TryParse([NotNullWhen(true)] string? text, out TemplateReference reference)
    {
        reference = default;
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length != text.Length)
        {
            return false;
        }

        var builtIn = text.StartsWith(BuiltInPrefix, StringComparison.Ordinal);
        var rest = builtIn ? text[BuiltInPrefix.Length..] : text;
        var at = rest.IndexOf('@', StringComparison.Ordinal);
        var name = at < 0 ? rest : rest[..at];
        if (!IsName(name))
        {
            return false;
        }

        if (at < 0)
        {
            // A built-in template is always named with its version: its numbers are part of the product.
            if (builtIn)
            {
                return false;
            }

            reference = new TemplateReference(name, false, null, null);
            return true;
        }

        var pin = rest[(at + 1)..];
        if (pin.StartsWith("sha256:", StringComparison.Ordinal))
        {
            var hash = pin["sha256:".Length..];
            if (hash.Length != 64 || !hash.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }

            reference = new TemplateReference(name, builtIn, null, hash);
            return true;
        }

        if (int.TryParse(pin, NumberStyles.None, CultureInfo.InvariantCulture, out var version) && version > 0 && pin[0] != '0')
        {
            reference = new TemplateReference(name, builtIn, version, null);
            return true;
        }

        return false;
    }

    /// <summary>Whether a text is a valid template name.</summary>
    /// <param name="name">The name.</param>
    public static bool IsName(string? name) =>
        name is { Length: > 0 and <= 100 } && name[0] is >= 'a' and <= 'z' && name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '-' or '_');

    /// <summary>The reference pinned by identity.</summary>
    /// <param name="identity">The identity.</param>
    public TemplateReference PinnedTo(string identity) => this with { Version = null, Identity = identity };

    /// <inheritdoc />
    public override string ToString()
    {
        var name = IsBuiltIn ? BuiltInPrefix + Name : Name;
        return Identity is not null ? $"{name}@sha256:{Identity}"
            : Version is not null ? $"{name}@{Version.Value.ToString(CultureInfo.InvariantCulture)}"
            : name;
    }
}
