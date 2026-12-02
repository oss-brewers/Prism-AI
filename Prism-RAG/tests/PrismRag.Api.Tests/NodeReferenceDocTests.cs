using System.Reflection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.AI.Canvas;

namespace PrismRag.Api.Tests;

/// <summary>
/// The node reference of the documentation (WP-6.17): generated from the descriptors of every node type the platform
/// builds, so that it covers every entry of the catalogue. With <c>PRISMRAG_UPDATE_DOCS=1</c> the test writes the page
/// instead of comparing it.
/// </summary>
[Trait("Category", "Unit")]
public sealed class NodeReferenceDocTests
{
    /// <summary>The node types of the platform: every factory with a constructor of no arguments in its assemblies.</summary>
    private static IReadOnlyList<NodeDescriptor> Descriptors()
    {
        var folder = AppContext.BaseDirectory;
        var assemblies = Directory.EnumerateFiles(folder, "PrismRag.*.dll")
            .Where(path => !Path.GetFileName(path).Contains("Test", StringComparison.Ordinal) && !Path.GetFileName(path).Contains("Fixtures", StringComparison.Ordinal))
            .Select(path => Assembly.LoadFrom(path));
        return [.. assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => typeof(IWorkflowNodeFactory).IsAssignableFrom(type) && type is { IsAbstract: false, IsInterface: false } && type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes) is not null)
            .Select(type => ((IWorkflowNodeFactory)Activator.CreateInstance(type, nonPublic: true)!).Descriptor)
            .DistinctBy(descriptor => (descriptor.TypeId, descriptor.Category))];
    }

    private static string PagePath()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
        {
            folder = folder.Parent;
        }

        return Path.Combine(folder?.FullName ?? throw new InvalidOperationException("The solution folder was not found."), "docs", "reference", "nodes.md");
    }

    [Fact]
    public void The_node_reference__is_the_page_the_descriptors_give__and_covers_every_node_type()
    {
        var descriptors = Descriptors();
        var page = NodeReference.Render(descriptors);
        var path = PagePath();
        if (Environment.GetEnvironmentVariable("PRISMRAG_UPDATE_DOCS") == "1")
        {
            File.WriteAllText(path, page);
        }

        descriptors.Select(descriptor => descriptor.TypeId).Should().Contain(["begin", "agent", "categorize", "loop", "parser", "indexer", "http-request", "code"]);
        foreach (var descriptor in descriptors.Where(descriptor => descriptor.TypeId != "debug.seed"))
        {
            page.Should().Contain($"(`{descriptor.TypeId}`)", "the reference covers {0}", descriptor.TypeId);
        }

        File.ReadAllText(path).ReplaceLineEndings("\n").Should().Be(page, "docs/reference/nodes.md is generated: run this test with PRISMRAG_UPDATE_DOCS=1 to write it again");
    }

    [Fact]
    public void A_type_is_described_with_its_ports__values__settings_and_body()
    {
        var page = NodeReference.Render(
        [
            new NodeDescriptor
            {
                TypeId = "test.loop",
                DisplayName = "Test loop",
                Category = NodeCategory.Shared,
                Description = "Repeats.",
                ConfigSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"maxCount":{"type":"integer","title":"Most rounds","default":10},"mode":{"type":["string","null"],"enum":["a","b"]},"model":{"type":"string","x-prismrag-resource":"model","description":"A | B"},"raw":{}},"required":["maxCount"]}"""),
                Inputs = [new NodePort("in", "text", AllowsMultiple: false)],
                Outputs = [new NodePort("default", "message")],
                ConfiguredOutputs = "cases",
                ConfiguredValues = "outputs",
                OutputValues = [new NodeValue("count", NodeValueTypes.Number, "The rounds.")],
                BodyScope = "loop",
                BodyValues = [new NodeValue("index", NodeValueTypes.Number, "The round.")],
                RequestPorts = ["approval"],
                RequiresSandbox = true,
                Repeatable = false,
            },
            new NodeDescriptor { TypeId = "test.plain", DisplayName = "Plain", Category = NodeCategory.Agent },
            new NodeDescriptor { TypeId = DebugSeedNodeFactory.TypeId, DisplayName = "Seed", Category = NodeCategory.Agent, UiHints = new Dictionary<string, string> { [DebugSeedNodeFactory.HiddenHint] = "true" } },
        ]);

        page.Should().Contain("### Test loop (`test.loop`)").And.Contain("Repeats.")
            .And.Contain("It is a container: its body is a graph of its own; may wait for a person: approval; runs code in the operator's sandbox; asks for confirmation before repeating its effect after a recovery.")
            .And.Contain("**Ports:** `default` (message), one per item of `cases`, by its name · **Input:** `in` (text, one edge)")
            .And.Contain("| `count` | number | The rounds. |").And.Contain("And one value per item of `outputs`, by its name and type.")
            .And.Contain("Its body reads (`{{loop.…}}`)").And.Contain("| `index` | number | The round. |")
            .And.Contain("| `maxCount` | integer | yes | Most rounds; default `10` |")
            .And.Contain("| `mode` | string or null | no | one of `a`, `b` |")
            .And.Contain("| `model` | string | no | A \\| B; names a model |")
            .And.Contain("| `raw` | any | no |  |")
            .And.Contain("### Plain (`test.plain`)").And.Contain("**Settings:** none.")
            .And.NotContain("Seed");
    }
}
