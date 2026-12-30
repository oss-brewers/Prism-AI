using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Prism.Studio.Canvas;
using Xunit;

namespace Prism.Studio.Extensions.Testing;

/// <summary>What an import of a template into an empty workspace gave: the designs made, as <c>solution/design</c>, and the validation's errors, each
/// as <c>design: code pointer</c>.</summary>
/// <param name="Designs">The designs made.</param>
/// <param name="Errors">The errors of their validation.</param>
public sealed record TemplateImport(IReadOnlyList<string> Designs, IReadOnlyList<string> Errors);

/// <summary>What TCK-TEMPLATE needs of a template source under test: the source, and a way to import a template into an empty workspace of a
/// Studio and validate what it made.</summary>
public abstract class SolutionTemplateFixture
{
    /// <summary>The source.</summary>
    public abstract ISolutionTemplateSource Source { get; }

    /// <summary>Imports a template into an empty workspace, with a model connection and a context binding where it needs one, and validates each
    /// design it made; null when the fixture has no Studio to import into, and the case is skipped.</summary>
    public virtual Func<SolutionTemplate, CancellationToken, Task<TemplateImport>>? Import => null;
}

/// <summary>
/// TCK-TEMPLATE (T12.2; STU-EXT-3, STU-EXT-4): what every solution template does, Studio's and an extension's alike. It has an identifier the gallery
/// can hold, a name and a description, and requires only capabilities a deployment can have; its package is a solution's package of the format
/// Studio reads, whose designs read as the kinds the manifest says; the package holds no secret's value; and it imports into an empty workspace and
/// validates without an error.
/// </summary>
/// <typeparam name="TFixture">The fixture of the source under test.</typeparam>
public abstract partial class SolutionTemplateConformanceTests<TFixture>(TFixture fixture)
    where TFixture : SolutionTemplateFixture
{
    /// <summary>The format of a solution package this kit reads.</summary>
    public const string PackageFormat = "prism.studio/solution-package/1";

    private static readonly string[] Capabilities = ["context", "sandbox", "memory"];

    private static readonly string[] SecretNames = ["value", "secret", "password", "apikey", "api_key", "token", "headervalues", "clientsecret"];

    /// <summary>The fixture.</summary>
    protected TFixture Fixture { get; } = fixture;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Each template has an identifier a name and a description, and requires only what a deployment can have.</summary>
    [Fact]
    public void Each_template__has_an_identifier_a_name_and_a_description__and_requires_only_what_a_deployment_can_have()
    {
        Assert.NotEmpty(Fixture.Source.Templates);
        Assert.Equal(Fixture.Source.Templates.Count, Fixture.Source.Templates.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count());
        foreach (var template in Fixture.Source.Templates)
        {
            Assert.Matches(IdPattern(), template.Id);
            Assert.False(string.IsNullOrWhiteSpace(template.Name), $"{template.Id} has no name.");
            Assert.False(string.IsNullOrWhiteSpace(template.Description), $"{template.Id} has no description.");
            Assert.All(template.Requires, capability => Assert.Contains(capability, Capabilities));
        }
    }

    /// <summary>Each package is a solution package whose designs read as their kinds.</summary>
    [Fact]
    public void Each_package__is_a_solution_package_whose_designs_read_as_their_kinds()
    {
        foreach (var template in Fixture.Source.Templates)
        {
            var (manifest, files) = Open(template);
            Assert.Equal(PackageFormat, manifest["format"]?.GetValue<string>());
            Assert.Equal("solution", manifest["kind"]?.GetValue<string>());
            var solution = Assert.Single(manifest["solutions"]!.AsArray())!;
            var designs = solution["designs"]!.AsArray();
            Assert.NotEmpty(designs);
            foreach (var design in designs)
            {
                var path = design!["document"]!.GetValue<string>();
                Assert.True(files.ContainsKey(path), $"{template.Id}: the package has no file '{path}'.");
                var reading = CanvasReader.Read(JsonNode.Parse(files[path]));
                Assert.True(reading.IsReadable, $"{template.Id}: the design '{design["slug"]}' does not read: {reading.Problem?.Message}");
                Assert.Equal(design["kind"]!.GetValue<string>(), CanvasSchema.Name(reading.Document.Kind));
            }

            var capabilities = manifest["requires"]?["capabilities"]?.AsArray().Select(c => c!.GetValue<string>()).ToHashSet(StringComparer.Ordinal) ?? [];
            Assert.True(capabilities.SetEquals(template.Requires), $"{template.Id}: the template requires what its manifest does not, or the other way round.");
        }
    }

    /// <summary>No package holds a secrets value.</summary>
    [Fact]
    public void No_package__holds_a_secrets_value()
    {
        foreach (var template in Fixture.Source.Templates)
        {
            var (_, files) = Open(template);
            foreach (var (path, bytes) in files.Where(f => f.Key.EndsWith(".json", StringComparison.Ordinal)))
            {
                var found = Secrets(JsonNode.Parse(bytes)).ToList();
                Assert.True(found.Count == 0, $"{template.Id}: '{path}' holds what looks like a secret's value at {string.Join(", ", found)}.");
            }
        }
    }

    /// <summary>Each template imports into an empty workspace and validates without an error.</summary>
    [Fact]
    public async Task Each_template__imports_into_an_empty_workspace_and_validates_without_an_error()
    {
        if (Fixture.Import is not { } import)
        {
            Assert.Skip("The fixture has no Studio to import into.");
            return;
        }

        foreach (var template in Fixture.Source.Templates)
        {
            var imported = await import(template, Ct);
            Assert.True(imported.Designs.Count > 0, $"{template.Id}: the import made no design.");
            Assert.True(imported.Errors.Count == 0, $"{template.Id}: {string.Join("; ", imported.Errors)}");
        }
    }

    private static (JsonNode Manifest, Dictionary<string, byte[]> Files) Open(SolutionTemplate template)
    {
        using var stream = template.OpenPackage();
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries.Where(e => !e.FullName.EndsWith('/')))
        {
            using var content = entry.Open();
            using var copy = new MemoryStream();
            content.CopyTo(copy);
            files[entry.FullName] = copy.ToArray();
        }

        Assert.True(files.ContainsKey("manifest.json"), $"{template.Id}: the package has no manifest.json.");
        return (JsonNode.Parse(files["manifest.json"])!, files);
    }

    private static IEnumerable<string> Secrets(JsonNode? node, string pointer = "")
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (name, value) in o)
                {
                    if (SecretNames.Contains(name.ToLowerInvariant()) && value is JsonValue v && v.TryGetValue<string>(out var text) && text.Length > 0)
                    {
                        yield return $"{pointer}/{name}";
                    }

                    foreach (var found in Secrets(value, $"{pointer}/{name}"))
                    {
                        yield return found;
                    }
                }

                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                {
                    foreach (var found in Secrets(a[i], $"{pointer}/{i}"))
                    {
                        yield return found;
                    }
                }

                break;
            default:
                break;
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9]*(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}
