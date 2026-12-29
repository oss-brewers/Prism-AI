using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Cli;
using Prism.Studio.Infrastructure.Localization;

namespace Prism.Studio.Docs.Tests;

/// <summary>T12.6: the documents under <c>docs/</c> against the product. The generated parts equal what <see cref="ReferenceWriter"/> writes from
/// the product now (<c>./build.ps1 docs -Fix</c> writes them); every link resolves; every code sample is part of a compiled source, parses, names
/// a route of the API or is a command line the command tree accepts; and every option, error code, validation code, node type and instrument that
/// exists is documented, and none that is documented is missing. <c>DocsSamplesTests</c> (the end-to-end tier) runs the builders' pipeline sample
/// against the end-to-end host.</summary>
public sealed partial class DocsBuildTests
{
    [Fact]
    public void Each_generated_part_equals_its_committed_copy()
    {
        var stale = new List<string>();
        foreach (var (relative, text) in ReferenceWriter.All())
        {
            var path = Path.Combine(Docs.Root, relative);
            if (Environment.GetEnvironmentVariable(Docs.UpdateVariable) == "1")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
            }

            if (!File.Exists(path) || File.ReadAllText(path).ReplaceLineEndings("\n") != text)
            {
                stale.Add(relative);
            }
        }

        stale.Should().BeEmpty("the generated documents are written from the product: run ./build.ps1 docs -Fix, review the difference and commit it");
    }

    [Fact]
    public void Every_link_resolves()
    {
        var broken = new List<string>();
        foreach (var file in Docs.Files())
        {
            foreach (var link in Docs.Links(Docs.Read(file)))
            {
                if (link.StartsWith("http://", StringComparison.Ordinal) || link.StartsWith("https://", StringComparison.Ordinal) || link.StartsWith("mailto:", StringComparison.Ordinal))
                {
                    continue;
                }

                var (target, anchor) = link.Split('#', 2) is [var t, var a] ? (t, a) : (link, null);
                var path = target.Length == 0 ? Path.Combine(Docs.Root, file) : Path.GetFullPath(Path.Combine(Docs.Root, Path.GetDirectoryName(file)!, target));
                if (!File.Exists(path) && !Directory.Exists(path))
                {
                    broken.Add($"{file}: {link} (no such file)");
                }
                else if (anchor is not null && path.EndsWith(".md", StringComparison.Ordinal) && !Docs.Anchors(File.ReadAllText(path).ReplaceLineEndings("\n")).Contains(anchor))
                {
                    broken.Add($"{file}: {link} (no such heading)");
                }
                else if (!path.StartsWith(Docs.RepositoryRoot, StringComparison.OrdinalIgnoreCase))
                {
                    broken.Add($"{file}: {link} (outside the repository)");
                }
            }
        }

        broken.Should().BeEmpty();
    }

    [Fact]
    public void Every_csharp_sample_is_part_of_a_source_the_build_compiles()
    {
        var faults = new List<string>();
        foreach (var sample in AllSamples().Where(s => s.Language == "csharp"))
        {
            var marker = SnippetMarker().Match(sample.Marker);
            if (!marker.Success)
            {
                faults.Add($"{sample}: a C# sample names the source it is taken from, as <!-- snippet: path -->");
                continue;
            }

            var source = Path.Combine(Docs.ProductRoot, marker.Groups["path"].Value);
            if (!File.Exists(source))
            {
                faults.Add($"{sample}: {marker.Groups["path"].Value} does not exist");
                continue;
            }

            if (!Contains(Trimmed(File.ReadAllText(source)), Trimmed(sample.Code)))
            {
                faults.Add($"{sample}: the sample is no longer part of {marker.Groups["path"].Value}");
            }
        }

        faults.Should().BeEmpty();
    }

    [Fact]
    public void Every_json_sample_parses()
    {
        var faults = new List<string>();
        foreach (var sample in AllSamples().Where(s => s.Language == "json"))
        {
            try
            {
                using var _ = JsonDocument.Parse(sample.Code);
            }
            catch (JsonException e)
            {
                faults.Add($"{sample}: {e.Message}");
            }
        }

        faults.Should().BeEmpty();
    }

    [Fact]
    public void Every_http_sample_names_a_route_of_the_API_and_sends_JSON()
    {
        using var description = JsonDocument.Parse(File.ReadAllText(Path.Combine(Docs.ProductRoot, "openapi", "v1.json")));
        var routes = description.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(p => p.Value.EnumerateObject().Select(o => (Method: o.Name.ToUpperInvariant(), Pattern: new Regex("^" + Regex.Replace(Regex.Escape(p.Name), @"\\\{[^}]+}", "[^/]+") + "$"))))
            .ToList();
        var faults = new List<string>();
        var samples = AllSamples().Where(s => s.Language == "http").ToList();
        samples.Should().NotBeEmpty();
        foreach (var sample in samples)
        {
            var lines = sample.Code.Split('\n');
            var request = RequestLine().Match(lines[0]);
            if (!request.Success)
            {
                faults.Add($"{sample}: the first line is a method and a path");
                continue;
            }

            var path = request.Groups["path"].Value.Split('?')[0];
            if (!path.StartsWith("/openai/", StringComparison.Ordinal) && !routes.Any(r => r.Method == request.Groups["method"].Value && r.Pattern.IsMatch(path)))
            {
                faults.Add($"{sample}: {request.Groups["method"].Value} {path} is not a route of openapi/v1.json");
            }

            var blank = Array.IndexOf(lines, string.Empty);
            if (blank > 0 && string.Join('\n', lines[(blank + 1)..]).Trim() is { Length: > 0 } body)
            {
                try
                {
                    using var _ = JsonDocument.Parse(body);
                }
                catch (JsonException e)
                {
                    faults.Add($"{sample}: the body is not JSON: {e.Message}");
                }
            }
        }

        faults.Should().BeEmpty();
    }

    [Fact]
    public void Every_command_line_sample_is_one_the_command_line_accepts()
    {
        var environment = new CliEnvironment { Out = TextWriter.Null, Error = TextWriter.Null, In = TextReader.Null, ConfigurationDirectory = Path.GetTempPath() };
        var root = CommandTree.Build(environment);
        var faults = new List<string>();
        var count = 0;
        foreach (var sample in AllSamples().Where(s => s.Language is "shell" or "sh" or "bash" or "powershell"))
        {
            foreach (var line in sample.Code.Replace("\\\n", " ", StringComparison.Ordinal).Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("prism-studio ", StringComparison.Ordinal)))
            {
                count++;
                var parsed = root.Parse(Arguments(line[("prism-studio ".Length)..]));
                if (parsed.Errors.Count > 0)
                {
                    faults.Add($"{sample}: {line}: {string.Join("; ", parsed.Errors.Select(e => e.Message))}");
                }
            }
        }

        count.Should().BeGreaterThan(5, "the guides show the command line");
        faults.Should().BeEmpty();
    }

    [Fact]
    public void Every_option_that_exists_is_documented_and_every_documented_one_exists()
    {
        var reference = Docs.Read("reference/configuration.md");
        var sources = SourceFiles().ToList();
        var literals = sources.SelectMany(s => SettingLiteral().Matches(s.Text).Select(m => m.Groups["key"].Value.TrimEnd(':'))).ToHashSet(StringComparer.Ordinal);
        literals.Should().Contain("Prism:Studio:Host");
        var all = string.Join('\n', Docs.Files().Select(Docs.Read));
        literals.Where(key => !all.Contains($"`{key}", StringComparison.Ordinal)).Should().BeEmpty("every setting the code reads is documented");

        foreach (var section in ReferenceWriter.OptionsSections())
        {
            reference.Should().Contain($"## `{section.Key}`");
            foreach (var key in section.Keys)
            {
                reference.Should().Contain($"`{key.Key}`");
            }
        }

        // A setting the documents name exists: in the reference, as a literal of the code, or as a key a host reads by hand below a section the code
        // names (a password's ...File key is read with the name of its value, as SuiteMigrator.Password does).
        var text = string.Join('\n', sources.Select(s => s.Text));
        var missing = new List<string>();
        foreach (var file in Docs.Files().Where(f => f != "reference/configuration.md"))
        {
            foreach (Match match in SettingLiteral().Matches(Docs.Read(file)))
            {
                var key = match.Groups["key"].Value.TrimEnd(':');
                var known = reference.Contains($"`{key}`", StringComparison.Ordinal) || reference.Contains($"`{key}:", StringComparison.Ordinal) || literals.Contains(key)
                            || (literals.Any(l => key.StartsWith(l + ":", StringComparison.Ordinal)) && key.Split(':')[^1] is var last && (text.Contains($"\"{last}\"", StringComparison.Ordinal)
                                    || (last.EndsWith("File", StringComparison.Ordinal) && text.Contains($"\"{last[..^4]}\"", StringComparison.Ordinal))));
                if (!known)
                {
                    missing.Add($"{file}: {key}");
                }
            }
        }

        missing.Should().BeEmpty("a setting the documents name is one the product reads");
    }

    [Fact]
    public void Every_error_code_validation_code_node_type_and_instrument_is_documented_and_none_that_is_documented_is_missing()
    {
        var errors = Docs.Read("reference/errors.md");
        CodesIn(errors, ErrorAnchor()).Should().BeEquivalentTo(ProblemTexts.Codes, "the error reference lists every problem code with words, and ErrorMessageReviewTests holds that every code has them");

        var validation = Docs.Read("reference/validation.md");
        CodesIn(validation, RuleAnchor()).Should().BeEquivalentTo(RuleCatalogue.All.Select(r => r.Code));

        var nodes = Docs.Read("reference/nodes.md");
        var documentedTypes = Docs.Anchors(nodes).Where(a => a.Contains('-', StringComparison.Ordinal) && !a.Contains(' ', StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        foreach (var descriptor in BuiltInNodes.Instance.Describe())
        {
            foreach (var kind in descriptor.Kinds)
            {
                documentedTypes.Should().Contain($"{Canvas.CanvasSchema.Name(kind)}-{descriptor.TypeId}");
            }
        }

        using var telemetry = JsonDocument.Parse(File.ReadAllText(Path.Combine(Docs.ProductRoot, "deploy", "telemetry.json")));
        var instruments = telemetry.RootElement.GetProperty("instruments").EnumerateArray().Select(i => i.GetProperty("name").GetString()!).ToHashSet(StringComparer.Ordinal);
        var attributes = telemetry.RootElement.GetProperty("attributes").EnumerateArray()
            .Concat(telemetry.RootElement.GetProperty("instruments").EnumerateArray().SelectMany(i => i.GetProperty("attributes").EnumerateArray()))
            .Concat(telemetry.RootElement.GetProperty("spans").EnumerateArray().SelectMany(s => s.GetProperty("attributes").EnumerateArray()))
            .Select(a => a.GetString()!).ToHashSet(StringComparer.Ordinal);
        var telemetryDoc = Docs.Read("reference/telemetry.md");
        instruments.Where(i => !telemetryDoc.Contains($"`{i}`", StringComparison.Ordinal)).Should().BeEmpty();

        // What the guides name exists: a validation code, an instrument or attribute, an error code they link to.
        var unknown = new List<string>();
        var rules = RuleCatalogue.All.Select(r => r.Code).ToHashSet(StringComparer.Ordinal);
        foreach (var file in Docs.Files())
        {
            var text = Docs.Read(file);
            unknown.AddRange(RuleCode().Matches(text).Select(m => m.Value).Where(c => !rules.Contains(c)).Select(c => $"{file}: {c}"));
            unknown.AddRange(InstrumentName().Matches(text).Select(m => m.Groups["name"].Value).Where(n => !instruments.Contains(n) && !attributes.Contains(n)).Select(n => $"{file}: {n}"));
        }

        unknown.Should().BeEmpty();
    }

    private static IEnumerable<CodeSample> AllSamples() => Docs.Files().SelectMany(Docs.Samples);

    private static IEnumerable<string> CodesIn(string text, Regex anchor) => anchor.Matches(text).Select(m => m.Groups["code"].Value);

    /// <summary>The C# files of the product the build compiles, with their text: not the moved code that waits in <c>Received/</c>, nor what is generated.</summary>
    private static IEnumerable<(string Path, string Text)> SourceFiles() =>
        new[] { "src", "hosts" }.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(Docs.ProductRoot, folder), "*.cs", SearchOption.AllDirectories))
            .Where(f => !Regex.IsMatch(f, @"[\\/](bin|obj|Received|Generated|node_modules)[\\/]"))
            .Select(f => (f, File.ReadAllText(f)));

    private static string[] Trimmed(string code) => [.. code.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];

    private static bool Contains(string[] source, string[] sample)
    {
        for (var start = 0; start + sample.Length <= source.Length; start++)
        {
            if (source.AsSpan(start, sample.Length).SequenceEqual(sample))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A command line's arguments, split at spaces outside quotes.</summary>
    private static string[] Arguments(string line) =>
        [.. ArgumentPattern().Matches(line).Select(m => m.Groups["quoted"].Success ? m.Groups["quoted"].Value : m.Value)];

    [GeneratedRegex(@"^<!--\s*snippet:\s*(?<path>\S+)\s*-->$")]
    private static partial Regex SnippetMarker();

    [GeneratedRegex(@"^(?<method>GET|POST|PUT|PATCH|DELETE)\s+(?<path>/\S*)")]
    private static partial Regex RequestLine();

    [GeneratedRegex(@"""(?<quoted>[^""]*)""|'(?<quoted>[^']*)'|\S+")]
    private static partial Regex ArgumentPattern();

    [GeneratedRegex(@"(?<key>Prism:Studio:(?:[A-Za-z]+|<[A-Za-z]+>)(?::(?:[A-Za-z]+|<[A-Za-z]+>))*:?)")]
    private static partial Regex SettingLiteral();

    [GeneratedRegex(@"<a id=""(?<code>studio\.[a-z_.]+)""></a>")]
    private static partial Regex ErrorAnchor();

    [GeneratedRegex(@"<a id=""cnv-\d{3}""></a>`(?<code>CNV-\d{3})`")]
    private static partial Regex RuleAnchor();

    [GeneratedRegex(@"\bCNV-\d{3}\b")]
    private static partial Regex RuleCode();

    [GeneratedRegex(@"`(?<name>prism\.studio\.[a-z_.]+)`")]
    private static partial Regex InstrumentName();
}
