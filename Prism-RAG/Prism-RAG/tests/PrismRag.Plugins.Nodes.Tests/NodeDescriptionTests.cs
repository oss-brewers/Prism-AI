using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>
/// What the plugin's node types say of themselves, in the catalogue and in the form the canvas draws, against the
/// committed node reference (<c>docs/reference/nodes.md</c>): their names, ports, values and settings.
/// </summary>
[Trait("Category", "Unit")]
public sealed class NodeDescriptionTests
{
    // Made again on each read: a list kept for the whole run would hold what the first test made, and mutation testing
    // switches the code under test between tests of one run.
    private static List<NodeDescriptor> Descriptors =>
        [.. typeof(NodesPlugin).Assembly.GetTypes()
            .Where(type => typeof(IWorkflowNodeFactory).IsAssignableFrom(type) && type is { IsAbstract: false } && type.GetConstructor(Type.EmptyTypes) is not null)
            .Select(type => ((IWorkflowNodeFactory)Activator.CreateInstance(type)!).Descriptor)];

    public static TheoryData<string> Types => [.. Descriptors.Select(descriptor => descriptor.TypeId).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Types))]
    public void A_node_type__is_described_as_in_the_node_reference(string type)
    {
        var descriptor = Descriptors.Single(candidate => candidate.TypeId == type);

        var described = Sections(NodeReference.Render([descriptor])).Single();

        Sections(File.ReadAllText(ReferencePath())).Should().Contain(described, "docs/reference/nodes.md is generated; NodeReferenceDocTests says how to write it again");
    }

    [Fact]
    public void Every_node_type_of_the_plugin__is_covered()
    {
        Descriptors.Should().HaveCount(20);
    }

    [Fact]
    public void The_containers__and_only_they__are_marked_so_for_the_canvas__and_begin_names_its_modes()
    {
        Descriptors.Where(descriptor => descriptor.UiHints.GetValueOrDefault("container") == "true").Select(descriptor => descriptor.TypeId)
            .Should().BeEquivalentTo("iteration", "loop", "parallel");
        Descriptors.Where(descriptor => descriptor.UiHints.ContainsKey("container")).Should().HaveCount(3);
        Descriptors.Single(descriptor => descriptor.TypeId == "begin").UiHints["modes"].Should().Be("conversational,task,webhook");
    }

    // The part of each node type: from its heading to the next.
    private static List<string> Sections(string page)
    {
        var lines = page.ReplaceLineEndings("\n").Split('\n');
        var starts = Enumerable.Range(0, lines.Length).Where(index => lines[index].StartsWith("### ", StringComparison.Ordinal)).ToList();
        return [.. starts.Select(start => string.Join('\n', lines.Skip(start).TakeWhile((line, offset) => offset == 0 || !(line.StartsWith("### ", StringComparison.Ordinal) || line.StartsWith("## ", StringComparison.Ordinal)))).Trim())];
    }

    private static string ReferencePath()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
        {
            folder = folder.Parent;
        }

        return Path.Combine(folder?.FullName ?? throw new InvalidOperationException("The solution folder was not found."), "docs", "reference", "nodes.md");
    }
}
