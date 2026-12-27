using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.References;

namespace Prism.Studio.Canvas.Tests.References;

/// <summary>The values a document names in fields with <c>x-accepts</c> (T6.4), which the resolver looks up.</summary>
public sealed class AcceptedValuesTests
{
    private static readonly NodeCatalogue Nodes = NodeCatalogue.From([BuiltInNodes.Instance]);

    [Fact]
    public void Every_named_value_is_found_with_what_accepts_it_bodies_included_and_references_and_empty_values_left_out()
    {
        var document = CanvasReader.Read("""
            {"schemaVersion":"2.0","kind":"flow","nodes":[
              {"id":"begin","type":"begin","config":{"mode":"task"}},
              {"id":"a","type":"agent","config":{"design":"billing","model":"default"}},
              {"id":"b","type":"agent","config":{"design":"{{begin.agent}}","model":""}},
              {"id":"loop","type":"iteration","config":{"items":"{{begin.items}}"},"body":{"nodes":[
                {"id":"c","type":"code","config":{"profile":"small","language":"python","code":"x"}}],"edges":[]}}],"edges":[]}
            """).Document!;

        var values = AcceptedValues.Of(document, Nodes);

        values.Select(v => (v.NodeId, Kind: v.Accepts.Kind + ":" + string.Join(',', v.Accepts.Arguments), v.Value, v.Pointer)).Should().Equal(
            ("a", "design:agent", "billing", "/nodes/1/config/design"),
            ("a", "model:chat", "default:chat", "/nodes/1/config/model"),
            ("c", "catalogue:sandbox", "small", "/nodes/3/body/nodes/0/config/profile"));
    }

    [Fact]
    public void A_node_of_an_unknown_type_names_nothing()
    {
        var document = CanvasReader.Read("""{"schemaVersion":"2.0","kind":"agent","nodes":[{"id":"x","type":"robot","config":{"design":"billing"}}],"edges":[]}""").Document!;

        AcceptedValues.Of(document, Nodes).Should().BeEmpty();
    }
}
