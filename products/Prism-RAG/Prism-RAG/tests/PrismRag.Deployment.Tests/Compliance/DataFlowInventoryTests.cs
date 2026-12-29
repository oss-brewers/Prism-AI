using PrismRag.Abstractions.Plugins;

namespace PrismRag.Deployment.Tests.Compliance;

/// <summary>
/// The data-flow inventory (WP-10.7; NFR-PRIV-001, 006; product E5-3) is generated from the code: every port is either a
/// store or destination of it or works in the process, every plugin compiled into the hosts is listed under its entry,
/// every key of the options catalogue that names an endpoint belongs to an entry (or is an address of the platform's own),
/// every section an entry names exists, and the tables of <c>docs/operate/data-flow-inventory.md</c> are the ones the code
/// gives. With <c>PRISM_RAG_UPDATE_DOCS=1</c> the test writes the tables instead of comparing them; in the evidence pack's
/// run it writes the inventory to the pack.
/// </summary>
public sealed class DataFlowInventoryTests
{
    private static readonly IReadOnlyList<PluginManifest> _plugins = DataFlowInventory.Plugins(OptionsCatalogue.LoadAssemblies());

    private static string PagePath => Path.Combine(PackFiles.Solution, "docs", "operate", "data-flow-inventory.md");

    [Fact(Skip = "Retired with the platform's documents on 2026-12-26; C7.6 rebuilds the evidence pack against products/Prism-RAG/design (STATUS, section 5)")]
    public void Every_port__is_a_store_or_destination__or_works_in_the_process()
    {
        var covered = DataFlowInventory.Entries.SelectMany(entry => entry.Ports).Concat(DataFlowInventory.InProcess).ToHashSet();

        DataFlowInventory.AllPorts.Should().HaveCountGreaterThan(20);
        DataFlowInventory.AllPorts.Where(port => !covered.Contains(port)).Should().BeEmpty("a new port is placed in the data-flow inventory (tests/PrismRag.Deployment.Tests/Compliance/DataFlowInventory.cs)");
        DataFlowInventory.Entries.SelectMany(entry => entry.Ports).Intersect(DataFlowInventory.InProcess).Should().BeEmpty("a port that calls out is not also in the process");
    }

    [Fact(Skip = "Retired with the platform's documents on 2026-12-26; C7.6 rebuilds the evidence pack against products/Prism-RAG/design (STATUS, section 5)")]
    public void Every_key_that_names_an_endpoint__belongs_to_a_store_or_destination()
    {
        var endpoints = OptionsCatalogue.Current.Entries.Where(DataFlowInventory.IsEndpoint).Select(entry => entry.Key).ToList();
        var unclaimed = endpoints
            .Where(key => !DataFlowInventory.Inbound.Contains(key, StringComparer.OrdinalIgnoreCase) && !DataFlowInventory.Entries.Any(entry => DataFlowInventory.Claims(entry, key, _plugins)))
            .ToList();

        endpoints.Should().Contain(["ConnectionStrings:prismrag", "OTEL_EXPORTER_OTLP_ENDPOINT", "Prism:Rag:Plugins:Catalogue:search.qdrant:Endpoint"], "the endpoints are found by their names");
        unclaimed.Should().BeEmpty("each of these keys names where the platform sends or keeps data: add it to an entry of the data-flow inventory, or to its inbound addresses");
    }

    [Fact(Skip = "Retired with the platform's documents on 2026-12-26; C7.6 rebuilds the evidence pack against products/Prism-RAG/design (STATUS, section 5)")]
    public void Every_plugin__is_listed_under_an_entry__or_has_a_port_that_works_in_the_process()
    {
        var flows = DataFlowInventory.Resolve(OptionsCatalogue.Current, _plugins);
        var listed = flows.SelectMany(flow => flow.Plugins).ToHashSet(StringComparer.Ordinal);

        _plugins.Should().HaveCountGreaterThan(50, "the plugins compiled into the hosts are found");
        _plugins.Where(plugin => !listed.Contains(plugin.Id) && !plugin.Implements.All(DataFlowInventory.InProcess.Contains)).Select(plugin => plugin.Id)
            .Should().BeEmpty("a plugin that keeps or sends data is listed under its store or destination");
        flows.Single(flow => flow.Entry.Name == "Remote parsers, converters and transcription").Plugins.Should().Equal("parsing.docling", "parsing.document-intelligence", "parsing.media", "parsing.office");
        flows.Single(flow => flow.Entry.Name == "Search store").Plugins.Should().Contain(["search.postgres", "search.qdrant", "search.elasticsearch", "search.opensearch", "search.azure-ai-search"]);
    }

    [Fact(Skip = "Retired with the platform's documents on 2026-12-26; C7.6 rebuilds the evidence pack against products/Prism-RAG/design (STATUS, section 5)")]
    public void Every_section_an_entry_names__exists_in_the_options_catalogue()
    {
        var keys = OptionsCatalogue.Current.Entries.Select(entry => entry.Key).ToList();
        var missing = DataFlowInventory.Entries.SelectMany(entry => entry.Prefixes.Select(prefix => (entry.Name, Prefix: prefix)))
            .Where(pair => !keys.Any(key => string.Equals(key, pair.Prefix, StringComparison.OrdinalIgnoreCase) || key.StartsWith(pair.Prefix + ":", StringComparison.OrdinalIgnoreCase)))
            .Select(pair => $"{pair.Name}: {pair.Prefix}");

        missing.Should().BeEmpty("a section the inventory names is one the hosts read");
        DataFlowInventory.Inbound.Should().BeSubsetOf(keys);
        DataFlowInventory.Entries.Should().OnlyContain(entry => entry.Categories.Count > 0 && entry.Categories.All(DataCategory.All.Contains));
        DataFlowInventory.Entries.Where(entry => entry.IsStore).Should().OnlyContain(entry => entry.Protection.Length > 0 && entry.Removal.Length > 0, "a store says how its data is protected and removed");
        DataCategory.All.Should().OnlyContain(category => DataFlowInventory.Entries.Any(entry => entry.IsStore && entry.Categories.Contains(category)), "every category is kept somewhere");
    }

    [Fact(Skip = "Retired with the platform's documents on 2026-12-26; C7.6 rebuilds the evidence pack against products/Prism-RAG/design (STATUS, section 5)")]
    public void The_page__holds_the_tables_the_code_gives()
    {
        var flows = DataFlowInventory.Resolve(OptionsCatalogue.Current, _plugins);
        var (stores, destinations, categories) = DataFlowInventory.Render(flows);
        var page = File.ReadAllText(PagePath).ReplaceLineEndings("\n");
        var expected = DataFlowInventory.Replace(DataFlowInventory.Replace(DataFlowInventory.Replace(page, "stores", stores), "destinations", destinations), "categories", categories);
        if (Environment.GetEnvironmentVariable("PRISM_RAG_UPDATE_DOCS") == "1")
        {
            File.WriteAllText(PagePath, expected);
            page = expected;
        }

        PackFiles.Write("data-flow/data-flow-inventory.json", DataFlowInventory.ToJson(flows));
        PackFiles.Write("data-flow/data-flow-inventory.md", expected);

        page.Should().Be(expected, "the tables of docs/operate/data-flow-inventory.md are generated: run DataFlowInventoryTests with PRISM_RAG_UPDATE_DOCS=1 to write them");
        stores.Should().Contain("| Search store |").And.Contain("`search.qdrant`");
        destinations.Should().Contain("| Model providers, through Prism Gateway |").And.NotContain("SMTP");
    }
}
