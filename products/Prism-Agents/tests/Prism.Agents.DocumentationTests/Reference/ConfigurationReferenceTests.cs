using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Configuration;
using Prism.Agents.Mcp;
using Prism.Agents.PrismRag;
using Prism.Agents.PrismWorkflow;
using Prism.Agents.Sandbox.Container;
using Prism.Agents.Sandbox.Executor;
using Prism.Agents.Sandbox.Remote;
using Prism.Agents.Stores.PostgreSql;

namespace Prism.Agents.DocumentationTests.Reference;

/// <summary>The configuration reference (<c>docs/operations/configuration.md</c>) is generated from the options classes and their documentation
/// comments (design 11, section 8: "the reference of every key is generated from the options types"), so that a key added, renamed or
/// removed, or a changed default, fails until the page is regenerated.</summary>
[Trait("Category", "Unit")]
public sealed partial class ConfigurationReferenceTests
{
    /// <summary>Every section of configuration a package of Prism-Agents binds, with its options class.</summary>
    internal static IReadOnlyList<(string Section, Type Options, string Package)> Sections { get; } =
    [
        .. typeof(PrismAgentsOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => ($"{PrismAgentsOptions.SectionName}:{p.Name}", p.PropertyType, "PrismAI.Agents")),
        (PostgreSqlStoreOptions.SectionName, typeof(PostgreSqlStoreOptions), "PrismAI.Agents.Stores.PostgreSql"),
        (PrismWorkflowRunHostOptions.SectionName, typeof(PrismWorkflowRunHostOptions), "PrismAI.Agents.PrismWorkflow"),
        (McpOptions.SectionName, typeof(McpOptions), "PrismAI.Agents.Mcp"),
        (PrismRagOptions.SectionName, typeof(PrismRagOptions), "PrismAI.Agents.PrismRag"),
        (ContainerSandboxOptions.SectionName, typeof(ContainerSandboxOptions), "PrismAI.Agents.Sandbox.Container"),
        (RemoteSandboxOptions.SectionName, typeof(RemoteSandboxOptions), "PrismAI.Agents.Sandbox.Remote"),
        ("Prism:Agents:Sandbox:Executor", typeof(ExecutorApplication).Assembly.GetType("Prism.Agents.Sandbox.Executor.ExecutorOptions", throwOnError: true)!, "PrismAI.Agents.Sandbox.Executor"),
    ];

    [Fact]
    public void The_configuration_reference_lists_every_key_of_every_options_class_with_its_default()
    {
        Docs.AssertGenerated("operations/configuration.md", "configuration", Generate());
    }

    [Fact]
    public void Each_key_of_a_section_that_a_package_reads_by_hand_is_read()
    {
        // The packages that bind no configuration binder read their section by hand: each scalar key the page lists must change the option.
        Check(new PostgreSqlStoreOptions(), PostgreSqlStoreOptions.SectionName, (o, c) => o.Bind(c));
        Check(new ContainerSandboxOptions(), ContainerSandboxOptions.SectionName, (o, c) => o.Bind(c));
        Check(new RemoteSandboxOptions(), RemoteSandboxOptions.SectionName, (o, c) => o.Bind(c));

        static void Check<T>(T fresh, string section, Action<T, IConfiguration> bind)
            where T : class, new()
        {
            foreach (var property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.SetMethod?.IsPublic == true))
            {
                if (OtherValue(property.PropertyType, property.GetValue(fresh)) is not { } text)
                {
                    continue;
                }

                var options = new T();
                bind(options, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [$"{section}:{property.Name}"] = text }).Build());
                Show(property.GetValue(options)).Should().NotBe(Show(property.GetValue(fresh)), $"{section}:{property.Name} is read by {typeof(T).Name}.Bind");
            }
        }
    }

    internal static string Generate()
    {
        var text = new StringBuilder();
        foreach (var (section, options, package) in Sections)
        {
            text.Append("### `").Append(section).Append("`\n\n");
            var summary = Clean(XmlDocs.Summary(options));
            text.Append(summary.Length > 1 ? summary : "—").Append(" Package: `").Append(package).Append("`.\n\n");
            text.Append("| Key | Type | Default | What it does |\n|---|---|---|---|\n");
            foreach (var row in Rows(options, Activator.CreateInstance(options), string.Empty, 0))
            {
                text.Append(CultureInfo.InvariantCulture, $"| `{row.Key}` | {row.Type} | {row.Default} | {row.Description} |\n");
            }

            text.Append('\n');
        }

        return text.ToString();
    }

    private static IEnumerable<(string Key, string Type, string Default, string Description)> Rows(Type type, object? instance, string prefix, int depth)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0 && p.GetMethod?.IsPublic == true)
            .Where(p => p.SetMethod?.IsPublic == true || IsComplex(p.PropertyType) || IsList(p.PropertyType, out _) || IsMap(p.PropertyType, out _)))
        {
            var key = prefix + property.Name;
            var value = instance is null ? null : property.GetValue(instance);
            // The default is a column of its own, so a comment's last sentence that states it is left out.
            var description = DefaultSentence().Replace(Clean(XmlDocs.Summary(property)), string.Empty);
            description = description.Length == 0 ? "—" : description;
            if (IsComplex(property.PropertyType) && depth < 4)
            {
                foreach (var row in Rows(property.PropertyType, value ?? Create(property.PropertyType), key + ":", depth + 1))
                {
                    yield return row;
                }
            }
            else if (IsList(property.PropertyType, out var item) && IsComplex(item) && depth < 4)
            {
                yield return (key, $"list of {item.Name}", Show(value), description);
                foreach (var row in Rows(item, Create(item), key + ":<n>:", depth + 1))
                {
                    yield return row;
                }
            }
            else if (IsMap(property.PropertyType, out var mapped))
            {
                yield return (key + ":<name>", TypeName(mapped), Show(value), description);
            }
            else
            {
                yield return (key, TypeName(property.PropertyType), Show(value), description);
            }
        }
    }

    private static object? Create(Type type) => type.GetConstructor(Type.EmptyTypes) is null ? null : Activator.CreateInstance(type);

    private static bool IsComplex(Type type) =>
        type.IsClass && type != typeof(string) && type != typeof(Uri) && !typeof(IEnumerable).IsAssignableFrom(type) && type.Namespace?.StartsWith("Prism.", StringComparison.Ordinal) == true;

    private static bool IsList(Type type, out Type item)
    {
        item = typeof(object);
        if (type == typeof(string) || IsMap(type, out _))
        {
            return false;
        }

        var enumerable = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>) ? type : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        if (enumerable is null)
        {
            return false;
        }

        item = enumerable.GetGenericArguments()[0];
        return true;
    }

    private static bool IsMap(Type type, out Type value)
    {
        value = typeof(object);
        var dictionary = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IDictionary<,>) ? type : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>));
        if (dictionary is null)
        {
            return false;
        }

        value = dictionary.GetGenericArguments()[1];
        return true;
    }

    private static string TypeName(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            return TypeName(underlying) + ", or empty";
        }

        if (type.IsEnum)
        {
            return "one of " + string.Join(", ", Enum.GetNames(type).Select(n => $"`{n}`"));
        }

        if (IsList(type, out var item))
        {
            return "list of " + (item.IsEnum ? string.Join(", ", Enum.GetNames(item).Select(n => $"`{n}`")) : TypeName(item));
        }

        return type switch
        {
            _ when type == typeof(bool) => "`true` or `false`",
            _ when type == typeof(int) || type == typeof(long) => "whole number",
            _ when type == typeof(double) || type == typeof(decimal) => "number",
            _ when type == typeof(TimeSpan) => "time span (`d.hh:mm:ss`)",
            _ when type == typeof(string) => "text",
            _ when type == typeof(Uri) => "URL",
            _ => type.Name,
        };
    }

    internal static string Show(object? value) => value switch
    {
        null => "none",
        bool b => b ? "`true`" : "`false`",
        string { Length: 0 } => "empty",
        string s => $"`{s}`",
        TimeSpan t => $"`{t.ToString("c", CultureInfo.InvariantCulture)}`",
        Enum e => $"`{e}`",
        IFormattable f => $"`{f.ToString(null, CultureInfo.InvariantCulture)}`",
        IDictionary { Count: 0 } => "empty",
        IEnumerable sequence when sequence.Cast<object?>().ToList() is { } items => items.Count == 0 ? "empty" : string.Join(", ", items.Select(Show)),
        _ => $"`{value}`",
    };

    // A value other than the default that the type parses from text, for the check of a section read by hand.
    private static string? OtherValue(Type type, object? current)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type switch
        {
            _ when type == typeof(bool) => current is true ? "false" : "true",
            _ when type == typeof(int) || type == typeof(long) => (current is IConvertible c && c.ToInt64(CultureInfo.InvariantCulture) == 7 ? "9" : "7"),
            _ when type == typeof(double) => current is 0.5 ? "0.25" : "0.5",
            _ when type == typeof(TimeSpan) => current is TimeSpan t && t == TimeSpan.FromSeconds(7) ? "00:00:09" : "00:00:07",
            _ when type == typeof(string) => "Host=documentation.example;Database=docs",
            _ when type == typeof(Uri) => "https://documentation.example/",
            _ when type.IsEnum => Enum.GetNames(type).FirstOrDefault(n => !Equals(Enum.Parse(type, n), current)),
            _ => null,
        };
    }

    // The design's references in a comment, such as "(design 06, section 8)" or "(SBX-11)", mean nothing to a reader of the reference.
    internal static string Clean(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"\s*\((?:[^()]*?\b(?:design \d+|[Dd]ocument \d+|WP-\d+\.\d+|(?!(?:SHA|UTF|ISO)-)(?:[A-Z]{2,4}-){1,2}\d+))[^()]*\)", string.Empty).Replace(" .", ".", StringComparison.Ordinal).Trim();

    [System.Text.RegularExpressions.GeneratedRegex(@"\s*Default(?: value)?: [^.`]*(?:\.\d[^.`]*)*\.\s*$")]
    private static partial System.Text.RegularExpressions.Regex DefaultSentence();
}
