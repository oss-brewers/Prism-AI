using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Prism.Agents.DocumentationTests;

/// <summary>The pages of <c>products/Prism-Agents/docs</c> and their generated blocks. A generated block is the text between
/// <c>&lt;!-- BEGIN GENERATED: name --&gt;</c> and <c>&lt;!-- END GENERATED: name --&gt;</c>; a test computes it from the code and
/// compares it with the page, and with <c>PRISM_UPDATE_SNAPSHOTS=1</c> writes it into the page instead.</summary>
internal static partial class Docs
{
    public static string RepositoryRoot { get; } = FindRoot();

    public static string AgentsRoot => Path.Combine(RepositoryRoot, "products", "Prism-Agents");

    public static string PathOf(string relative) => Path.Combine(AgentsRoot, "docs", relative.Replace('/', Path.DirectorySeparatorChar));

    public static string Read(string relative) => File.ReadAllText(PathOf(relative)).ReplaceLineEndings("\n");

    /// <summary>Compares the page's generated block with <paramref name="expected"/>, or writes it when snapshots are being updated.</summary>
    public static void AssertGenerated(string relative, string name, string expected)
    {
        var path = PathOf(relative);
        File.Exists(path).Should().BeTrue($"the page docs/{relative} exists");
        var text = File.ReadAllText(path).ReplaceLineEndings("\n");
        var begin = $"<!-- BEGIN GENERATED: {name} -->\n";
        var end = $"<!-- END GENERATED: {name} -->";
        var start = text.IndexOf(begin, StringComparison.Ordinal);
        var stop = text.IndexOf(end, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, $"docs/{relative} has the generated block '{name}'");
        stop.Should().BeGreaterThan(start, $"docs/{relative} closes the generated block '{name}'");
        var body = expected.TrimEnd('\n') + "\n";
        var current = text[(start + begin.Length)..stop];
        if (Environment.GetEnvironmentVariable("PRISM_UPDATE_SNAPSHOTS") == "1")
        {
            if (current != body)
            {
                File.WriteAllText(path, text[..(start + begin.Length)] + body + text[stop..]);
            }

            return;
        }

        current.Should().Be(body, $"the generated block '{name}' of docs/{relative} is current: run the documentation tests with PRISM_UPDATE_SNAPSHOTS=1 and review the change");
    }

    /// <summary>A Markdown table cell: pipes escaped, lines joined.</summary>
    public static string Cell(string? text) => string.IsNullOrWhiteSpace(text) ? "—" : WhiteSpace().Replace(text.Trim(), " ").Replace("|", "\\|", StringComparison.Ordinal);

    /// <summary>The rows of every Markdown table of a page, as their cells, header and separator rows left out.</summary>
    public static IEnumerable<string[]> TableRows(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            if (!line.StartsWith('|') || line.StartsWith("|---", StringComparison.Ordinal) || line.StartsWith("| ---", StringComparison.Ordinal))
            {
                continue;
            }

            var cells = SplitCells().Split(line.Trim().Trim('|')).Select(c => c.Trim().Replace("\\|", "|", StringComparison.Ordinal)).ToArray();
            yield return cells;
        }
    }

    /// <summary>The text of a cell without the backticks of code.</summary>
    public static string Unquote(string cell) => cell.Trim().Trim('`');

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "design", "Prism-Agents")) && Directory.Exists(Path.Combine(directory.FullName, "products", "Prism-Agents", "docs")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The documentation tests run in the suite's repository, where products/Prism-Agents/docs is.");
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();

    [GeneratedRegex(@"(?<!\\)\|")]
    private static partial Regex SplitCells();
}

/// <summary>The XML documentation of the assemblies this project references, read from the files beside them, as Markdown.</summary>
internal static partial class XmlDocs
{
    private static readonly Dictionary<Assembly, Dictionary<string, XElement>> Files = [];

    public static string Summary(MemberInfo member)
    {
        var id = member switch
        {
            Type t => "T:" + Name(t),
            PropertyInfo p => "P:" + Name(p.DeclaringType!) + "." + p.Name,
            FieldInfo f => "F:" + Name(f.DeclaringType!) + "." + f.Name,
            _ => throw new ArgumentException($"No documentation id for {member}."),
        };
        var assembly = member is Type type ? type.Assembly : member.DeclaringType!.Assembly;
        return Members(assembly).TryGetValue(id, out var element) && element.Element("summary") is { } summary ? Markdown(summary) : string.Empty;
    }

    private static string Name(Type type) => (type.FullName ?? type.Name).Replace('+', '.');

    private static Dictionary<string, XElement> Members(Assembly assembly)
    {
        lock (Files)
        {
            if (!Files.TryGetValue(assembly, out var members))
            {
                var path = Path.ChangeExtension(assembly.Location, ".xml");
                members = File.Exists(path)
                    ? XDocument.Load(path).Descendants("member").Where(m => m.Attribute("name") is not null).GroupBy(m => (string)m.Attribute("name")!).ToDictionary(g => g.Key, g => g.First())
                    : [];
                Files[assembly] = members;
            }

            return members;
        }
    }

    // <c> as code, <see cref> as the member's short name, <see langword> and <paramref> as code; everything else as its text.
    private static string Markdown(XElement element)
    {
        var text = new StringBuilder();
        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XText t:
                    text.Append(t.Value);
                    break;
                case XElement { Name.LocalName: "c" } c:
                    text.Append('`').Append(c.Value).Append('`');
                    break;
                case XElement { Name.LocalName: "see" or "seealso" } see:
                    var label = see.Value;
                    if (label.Length == 0)
                    {
                        label = see.Attribute("langword")?.Value ?? ShortName(see.Attribute("cref")?.Value ?? see.Attribute("href")?.Value ?? string.Empty);
                    }

                    text.Append('`').Append(label).Append('`');
                    break;
                case XElement { Name.LocalName: "paramref" or "typeparamref" } p:
                    text.Append('`').Append(p.Attribute("name")?.Value).Append('`');
                    break;
                case XElement other:
                    text.Append(Markdown(other));
                    break;
            }
        }

        return Docs.Cell(text.ToString());
    }

    private static string ShortName(string cref)
    {
        var name = cref.Contains(':', StringComparison.Ordinal) ? cref[(cref.IndexOf(':', StringComparison.Ordinal) + 1)..] : cref;
        var paren = name.IndexOf('(', StringComparison.Ordinal);
        if (paren >= 0)
        {
            name = name[..paren];
        }

        name = Generic().Replace(name, string.Empty);
        var parts = name.Split('.');
        return cref.StartsWith("T:", StringComparison.Ordinal) || parts.Length < 2 ? parts[^1] : $"{parts[^2]}.{parts[^1]}";
    }

    [GeneratedRegex(@"`+\d+")]
    private static partial Regex Generic();
}
