using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PrismRag.Deployment.Tests;

/// <summary>The documentation of one key: what it takes, what it is when nothing sets it, and what it does.</summary>
/// <param name="Key">The key, as the catalogue has it.</param>
/// <param name="Values">The values it takes: its type, and the range, length or choices its declaration allows.</param>
/// <param name="Default">Its value when nothing sets it, or a dash when the code has none to read.</param>
/// <param name="Description">What it does, from the documentation comment of the property or constant that reads it.</param>
public sealed record OptionDocumentation(string Key, string Values, string Default, string Description);

/// <summary>
/// The reference of the configuration options (WP-9.12, product E0-8): one entry for every key of the
/// <see cref="OptionsCatalogue"/>, with the values it takes, its default and its description, all read from the code: the
/// property's type and validation attributes, the value a new options object holds, and the property's documentation
/// comment from the XML documentation files beside the assemblies. A key that has no description is undocumented, and
/// <c>OptionsDocumentationTests</c> fails the build for it. The page is <c>docs/reference/options.md</c>.
/// </summary>
public static partial class OptionsDocumentation
{
    /// <summary>The documentation of the keys read by name, which no property or constant describes.</summary>
    private static readonly Dictionary<string, (string Values, string Default, string Description)> _byName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ConnectionStrings:prismrag"] = ("a connection string", "none", "The PostgreSQL database, as an Npgsql connection string. Without it, the hosts build it from `Prism:Rag:Database`."),
        ["Prism:Rag:Database:Host"] = ("a host name", "none", "The PostgreSQL server; with it, the connection string is built from the `Prism:Rag:Database` keys and the password file."),
        ["Prism:Rag:Database:Port"] = ("a whole number, 1 to 65535", "`5432`", "The port of the PostgreSQL server."),
        ["Prism:Rag:Database:Name"] = ("text", "`prismrag`", "The database."),
        ["Prism:Rag:Database:OwnerUser"] = ("text", "none", "The login that owns the schema, which the migrator uses; the hosts use it too when `User` is not set."),
        ["Prism:Rag:Database:User"] = ("text", "the owner", "The login the API host and the worker connect as; a member of the role `prismrag_app`."),
        ["Prism:Rag:Database:PasswordFile"] = ("a file path", "none", "A file holding the login's password, such as a container secret."),
        ["Prism:Rag:Database:Password"] = ("text", "none", "The login's password; prefer `PasswordFile`."),
        ["Prism:Rag:ForwardedHeaders:KnownNetworks:*"] = ("a list of networks in CIDR notation", "none", "The networks of the reverse proxies whose `X-Forwarded-*` headers the API host trusts."),
        ["Prism:Rag:ForwardedHeaders:KnownProxies:*"] = ("a list of IP addresses", "none", "The reverse proxies whose `X-Forwarded-*` headers the API host trusts."),
        ["Prism:Rag:Host:Roles:*"] = ("a list of roles, or `all`", "the host's own roles", "The roles a host runs, such as `api`, `ingestion` or `scheduler`."),
        ["ASPNETCORE_HTTP_PORTS"] = ("a list of ports, separated by semicolons", "`8080` in the images", "The ports the host listens on, on every address."),
        ["ASPNETCORE_URLS"] = ("a list of URLs, separated by semicolons", "none", "The addresses the host listens on; overrides `ASPNETCORE_HTTP_PORTS`."),
        ["ASPNETCORE_ENVIRONMENT"] = ("`Development`, `Production` or another name", "`Production`", "The environment of the API host; `Development` relaxes checks meant for production."),
        ["DOTNET_ENVIRONMENT"] = ("`Development`, `Production` or another name", "`Production`", "The environment of the worker and the migrator."),
        ["Logging:LogLevel:*"] = ("`Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical` or `None`", "`Information`", "The least level logged, by category; the runtime setting `logging.level` overrides it while the hosts run."),
        ["OTEL_EXPORTER_OTLP_ENDPOINT"] = ("a URI", "none", "Where the hosts send their traces, metrics and logs over OTLP."),
        ["OTEL_SERVICE_NAME"] = ("text", "the host's name", "The service name of the host's telemetry."),
        ["OTEL_RESOURCE_ATTRIBUTES"] = ("a list of `name=value` pairs, separated by commas", "none", "Attributes added to every signal of the host, such as `deployment.environment=production`."),
    };

    private static readonly Dictionary<Assembly, XDocument?> _documentation = [];

    /// <summary>The documentation of every key of the catalogue, in its order.</summary>
    public static IReadOnlyList<OptionDocumentation> Describe(OptionsCatalogue catalogue)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        var described = catalogue.Entries.ToDictionary(entry => entry.Key, Describe, StringComparer.OrdinalIgnoreCase);

        // A constant that names a list as a whole, such as the plugins to load, is described as the list is.
        return [.. catalogue.Entries.Select(entry => described[entry.Key] is { Description.Length: 0 } bare && described.TryGetValue($"{entry.Key}:*", out var list)
            ? bare with { Values = list.Values, Default = list.Default, Description = list.Description }
            : described[entry.Key])];
    }

    /// <summary>The page <c>docs/reference/options.md</c>: the keys grouped by section, each with its values, default and description.</summary>
    public static string Render(IReadOnlyList<OptionDocumentation> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var page = new StringBuilder();
        page.Append("# Configuration options\n\n");
        page.Append("**Level:** Reference · **Status:** Available now — generated from the hosts' code; a test fails when this page and the code differ, or when an option has no description\n\n");
        page.Append("## In short\n\n");
        page.Append("Every key the API host, the worker, the migrator and the sandbox executor read at start-up, with the values it takes, ");
        page.Append("its default and what it does. A key is set in `appsettings.json`, as an environment variable with `__` for each colon ");
        page.Append("(`Prism__Rag__Jobs__Queues__ingestion__Concurrency`), or on the command line. A `*` stands for a segment the deployment names: ");
        page.Append("a list's index or a dictionary's key. The settings an administrator changes while the platform runs are not here: see ");
        page.Append("[Configuration](../operate/configuration.md). A plugin's options are given under `Prism:Rag:Plugins:Catalogue:<plugin id>`, or, ");
        page.Append("for the plugin that provides an infrastructure port, under `Prism:Rag:Plugins:<port>:Options`. A dash in the default column ");
        page.Append("marks a key whose default is not a value of an options object: the code that reads it decides, as its description says.\n\n");
        page.Append(string.Create(CultureInfo.InvariantCulture, $"{options.Count} keys.\n"));
        foreach (var group in options.GroupBy(option => Section(option.Key)))
        {
            page.Append(group.Key.Contains(' ', StringComparison.Ordinal) ? $"\n## {group.Key}\n\n" : $"\n## `{group.Key}`\n\n");
            page.Append("| Key | Values | Default | Description |\n|---|---|---|---|\n");
            foreach (var option in group)
            {
                page.Append("| `").Append(option.Key).Append("` | ").Append(Cell(option.Values)).Append(" | ").Append(Cell(option.Default)).Append(" | ").Append(Cell(option.Description)).Append(" |\n");
            }
        }

        return page.ToString();
    }

    private static OptionDocumentation Describe(CatalogueEntry entry)
    {
        if (_byName.TryGetValue(entry.Key, out var named))
        {
            return new OptionDocumentation(entry.Key, named.Values, named.Default, named.Description);
        }

        if (entry is { Root: { } root, Path: [.., var property] })
        {
            return new OptionDocumentation(entry.Key, Values(property, entry.Key.EndsWith(":*", StringComparison.Ordinal)), StableDefault(root, entry.Path), Summary(property));
        }

        if (entry.Constant is { } constant)
        {
            return new OptionDocumentation(entry.Key, "text", "—", Summary(constant));
        }

        if (ProviderKey().Match(entry.Key) is { Success: true } provider)
        {
            return new OptionDocumentation(entry.Key, "the provider name of an enabled plugin", "the one enabled plugin that implements it", $"The plugin that provides the `{provider.Groups[1].Value}` port, by the provider name of its manifest.");
        }

        return new OptionDocumentation(entry.Key, "—", "—", string.Empty);
    }

    // The heading a key is listed under: its first two segments, or three for a plugin's own options and an
    // infrastructure port's.
    private static string Section(string key)
    {
        var parts = key.Split(':');
        if (parts.Length == 1)
        {
            return "Environment variables";
        }

        var length = parts is ["Prism", "Rag", "Plugins", "Catalogue", _, ..] ? 5 : parts is ["Prism", "Rag", "Plugins", _, ..] ? 4 : 3;
        return string.Join(':', parts.Take(Math.Min(length, parts.Length - 1)));
    }

    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).ReplaceLineEndings(" ");

    // The values a property takes: its type, and what its validation attributes allow.
    private static string Values(PropertyInfo property, bool element)
    {
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (element && OptionsCatalogue.ElementType(type) is { } inner)
        {
            type = Nullable.GetUnderlyingType(inner) ?? inner;
        }

        var parts = new List<string> { TypeName(type) };
        foreach (var attribute in property.GetCustomAttributes<ValidationAttribute>(inherit: true))
        {
            switch (attribute)
            {
                case RangeAttribute range:
                    parts.Add(string.Create(CultureInfo.InvariantCulture, $"{range.Minimum} to {range.Maximum}"));
                    break;
                case MinLengthAttribute minimum:
                    parts.Add(string.Create(CultureInfo.InvariantCulture, $"at least {minimum.Length}"));
                    break;
                case MaxLengthAttribute maximum:
                    parts.Add(string.Create(CultureInfo.InvariantCulture, $"at most {maximum.Length}"));
                    break;
                case StringLengthAttribute length:
                    parts.Add(string.Create(CultureInfo.InvariantCulture, $"{length.MinimumLength} to {length.MaximumLength} characters"));
                    break;
                case RequiredAttribute:
                    parts.Add("required");
                    break;
                default:
                    break;
            }
        }

        return element ? $"a list of {string.Join(", ", parts)}" : string.Join(", ", parts);
    }

    private static string TypeName(Type type) => type switch
    {
        _ when type == typeof(bool) => "`true` or `false`",
        _ when type.IsEnum => $"one of {string.Join(", ", Enum.GetNames(type).Select(name => $"`{name}`"))}",
        _ when type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte) || type == typeof(uint) || type == typeof(ulong) => "a whole number",
        _ when type == typeof(double) || type == typeof(float) || type == typeof(decimal) => "a number",
        _ when type == typeof(TimeSpan) => "a duration, `[d.]hh:mm:ss`",
        _ when type == typeof(Uri) => "a URI",
        _ when type == typeof(Guid) => "a GUID",
        _ when type == typeof(DateTimeOffset) || type == typeof(DateTime) => "a date and time",
        _ when type == typeof(Version) => "a version",
        _ when type == typeof(string) => "text",
        _ => "a value",
    };

    // A default that depends on the machine or differs from one object to the next, such as a worker's name made of the
    // machine's name and the process id, is not written down as a value.
    private static string StableDefault(Type root, IReadOnlyList<PropertyInfo> path)
    {
        var value = Default(root, path);
        return value != Default(root, path) || value.Contains(Environment.MachineName, StringComparison.OrdinalIgnoreCase)
            ? "set by the host when it starts"
            : value;
    }

    // The value a new options object holds for the key: the root type made with its constructor of no arguments, followed
    // along the path; a list's or dictionary's item is a new object of the item's type.
    private static string Default(Type root, IReadOnlyList<PropertyInfo> path)
    {
        object? current;
        try
        {
            current = Activator.CreateInstance(root, nonPublic: true);
        }
        catch (MissingMethodException)
        {
            return "—";
        }

        for (var index = 0; index < path.Count; index++)
        {
            var property = path[index];
            if (current is null)
            {
                return "none";
            }

            var value = property.GetValue(current);
            var last = index == path.Count - 1;
            if (!last && OptionsCatalogue.ElementType(Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType) is { } element)
            {
                try
                {
                    current = Activator.CreateInstance(element, nonPublic: true);
                }
                catch (MissingMethodException)
                {
                    return "—";
                }

                continue;
            }

            if (last)
            {
                return Format(value);
            }

            current = value;
        }

        return "—";
    }

    private static string Format(object? value) => value switch
    {
        null => "none",
        string { Length: 0 } => "empty",
        string text => $"`{text}`",
        bool flag => flag ? "`true`" : "`false`",
        TimeSpan span => $"`{span.ToString("c", CultureInfo.InvariantCulture)}`",
        Enum choice => $"`{choice}`",
        IFormattable formattable => $"`{formattable.ToString(null, CultureInfo.InvariantCulture)}`",
        IDictionary { Count: 0 } => "none",
        IEnumerable items when items.Cast<object?>().ToList() is { Count: 0 } => "none",
        IEnumerable items => string.Join(", ", items.Cast<object?>().Select(Format)),
        _ => "—",
    };

    // The summary of a member's documentation comment, as one line of Markdown; empty when it has none.
    private static string Summary(MemberInfo member)
    {
        foreach (var candidate in Candidates(member))
        {
            var id = $"{(candidate is FieldInfo ? 'F' : 'P')}:{candidate.DeclaringType!.FullName!.Replace('+', '.')}.{candidate.Name}";
            var summary = Documentation(candidate.DeclaringType.Assembly)?.Root?.Element("members")?.Elements("member")
                .FirstOrDefault(element => (string?)element.Attribute("name") == id)?.Element("summary");
            if (summary is not null && Text(summary) is { Length: > 0 } text)
            {
                return text;
            }
        }

        return string.Empty;
    }

    // The member, then the same property of the types it inherits from or implements, for an <inheritdoc/>.
    private static IEnumerable<MemberInfo> Candidates(MemberInfo member)
    {
        yield return member;
        if (member is not PropertyInfo property || property.DeclaringType is not { } type)
        {
            yield break;
        }

        for (var parent = type.BaseType; parent is not null; parent = parent.BaseType)
        {
            if (parent.GetProperty(property.Name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly) is { } inherited)
            {
                yield return inherited;
            }
        }

        foreach (var contract in type.GetInterfaces())
        {
            if (contract.GetProperty(property.Name) is { } declared)
            {
                yield return declared;
            }
        }
    }

    private static XDocument? Documentation(Assembly assembly)
    {
        lock (_documentation)
        {
            if (!_documentation.TryGetValue(assembly, out var document))
            {
                var path = Path.ChangeExtension(assembly.Location, ".xml");
                document = File.Exists(path) ? XDocument.Load(path) : null;
                _documentation[assembly] = document;
            }

            return document;
        }
    }

    private static string Text(XElement element)
    {
        var text = new StringBuilder();
        foreach (var node in element.Nodes())
        {
            text.Append(node switch
            {
                XText plain => plain.Value,
                XElement { Name.LocalName: "c" or "code" } code => $"`{code.Value}`",
                XElement { Name.LocalName: "see" or "seealso" } see when see.Attribute("langword") is { } word => $"`{word.Value}`",
                XElement { Name.LocalName: "see" or "seealso" } see when see.Attribute("cref") is { } reference => see.Value.Length > 0 ? see.Value : $"`{CrefName(reference.Value)}`",
                XElement { Name.LocalName: "see" or "seealso" } see when see.Attribute("href") is { } link => see.Value.Length > 0 ? see.Value : link.Value,
                XElement { Name.LocalName: "paramref" or "typeparamref" } parameter => $"`{(string?)parameter.Attribute("name")}`",
                XElement { Name.LocalName: "para" } paragraph => $" {Text(paragraph)} ",
                XElement other => Text(other),
                _ => string.Empty,
            });
        }

        return Whitespace().Replace(text.ToString(), " ").Trim();
    }

    // The last name of a reference such as T:PrismRag.Infrastructure.Jobs.JobOptions or M:A.B.C(System.String).
    private static string CrefName(string reference)
    {
        var name = reference.Contains(':', StringComparison.Ordinal) ? reference[(reference.IndexOf(':', StringComparison.Ordinal) + 1)..] : reference;
        var open = name.IndexOf('(', StringComparison.Ordinal);
        name = open >= 0 ? name[..open] : name;
        var dot = name.LastIndexOf('.', StringComparison.Ordinal);
        return dot >= 0 ? name[(dot + 1)..] : name;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex("^Prism:Rag:Plugins:([^:]+):Provider$")]
    private static partial Regex ProviderKey();
}
