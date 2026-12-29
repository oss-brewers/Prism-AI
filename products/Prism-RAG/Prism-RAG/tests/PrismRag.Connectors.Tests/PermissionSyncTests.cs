using System.Net;
using System.Text.Json;
using PrismRag.Abstractions.Connectors;
using PrismRag.Client;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Connectors.Tests;

/// <summary>
/// Permissions from the source (FR-CON-011; design document 07, section 3.3) against the fake source, through the API host
/// with ingestion: a document a member may read at the source is found by their retrieval; a permission change at the
/// source removes their access after the next sync, which fetches nothing and ingests nothing again; a permission sync
/// maps every item's principals again; and the workspace's owner reads every document throughout.
/// </summary>
[Trait("Category", "Component")]
public sealed class PermissionSyncTests(ConnectorsApiHost host) : IClassFixture<ConnectorsApiHost>
{
    private static Func<JsonElement, int> Counter(string name) => run => run.GetProperty("counters").GetProperty(name).GetInt32();

    [Fact]
    public async Task A_permission_change_at_the_source__removes_access_after_the_next_sync__without_ingesting_again()
    {
        var email = $"reader-{IdFactory.System.NewGuid():N}@example.com";
        using var owner = await host.OwnerAsync();
        using var reader = await host.MemberAsync("viewer", email);
        var prefix = ConnectorsApiHost.Prefix();
        var secret = $"{prefix}secret";
        var open = $"{prefix}open";
        host.Source.Add(secret, "The quarterly zebra figures are confidential.");
        host.Source.Add(open, "The zebra crossing is open to everyone.");
        host.Source.Permit(secret, SourcePrincipals.User(email.ToUpperInvariant()), SourcePrincipals.Group("finance@example.com"));
        var dataset = await SharedDatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix });
        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset, autoParse: true);
        await ConnectorsApiHost.RunsAsync(owner, source, link, 1);
        var documents = await IngestedAsync(owner, dataset, 2);
        var secretId = Id(documents, "secret.txt");
        var generation = Generation(documents, "secret.txt");

        (await FoundAsync(reader, dataset)).Should().BeEquivalentTo([secretId, Id(documents, "open.txt")], "the reader is named at the source");
        documents.Single(document => document.GetProperty("id").GetString() == secretId).GetProperty("access").GetProperty("principals").GetInt32().Should().Be(2, "the reader maps, and so does the group, which a token's groups are matched against: none is provisioned here (C6.2)");

        // At the source the secret item is now shared with someone else only.
        var fetches = host.Source.Fetches;
        host.Source.Permit(secret, SourcePrincipals.User("someone-else@example.com"));
        await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:sync");
        var synced = (await ConnectorsApiHost.RunsAsync(owner, source, link, 2))[0];
        var after = await ConnectorsApiHost.DocumentsAsync(owner, dataset);

        (Counter("permissions")(synced), Counter("skipped")(synced), Counter("updated")(synced)).Should().Be((1, 1, 0));
        host.Source.Fetches.Should().Be(fetches, "nothing is fetched again");
        Generation(after, "secret.txt").Should().Be(generation, "nothing is ingested again");
        (await FoundAsync(reader, dataset)).Should().Equal(Id(documents, "open.txt"));
        (await ConnectorsApiHost.SendAsync(reader, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{secretId}")).Status.Should().Be(HttpStatusCode.NotFound);
        (await ConnectorsApiHost.DocumentsAsync(reader, dataset)).Should().ContainSingle().Which.GetProperty("name").GetString().Should().EndWith("open.txt");
        (await FoundAsync(owner, dataset)).Should().Contain(secretId, "the workspace's owner reads every document");

        // A permission sync maps every item again, and gives the access back once the source does.
        host.Source.Permit(secret, SourcePrincipals.Group("finance@example.com"), SourcePrincipals.User(email));
        var (status, receipt) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links/{link}:sync-permissions");
        var permissions = (await ConnectorsApiHost.WaitForAsync(owner, $"api/v1/data-sources/{source}/links/{link}/runs",
            runs => runs.EnumerateArray().Any(run => run.GetProperty("kind").GetString() == "permissions" && run.GetProperty("status").GetString() != "running"),
            "the permission sync")).EnumerateArray().First(run => run.GetProperty("kind").GetString() == "permissions");

        status.Should().Be(HttpStatusCode.Accepted, receipt.ToString());
        (permissions.GetProperty("status").GetString(), Counter("permissions")(permissions), Counter("added")(permissions)).Should().Be(("succeeded", 1, 0), permissions.ToString());
        host.Source.Fetches.Should().Be(fetches);
        (await FoundAsync(reader, dataset)).Should().Contain(secretId);
    }

    [Fact]
    public async Task Anyone_at_the_source__opens_the_document__and_a_connector_that_reports_nothing_leaves_it_open()
    {
        using var owner = await host.OwnerAsync();
        using var reader = await host.MemberAsync("viewer");
        var prefix = ConnectorsApiHost.Prefix();
        var shared = $"{prefix}shared";
        host.Source.Add(shared, "The zebra handbook is for everyone.");
        host.Source.Permit(shared, SourcePrincipals.User("someone@example.com"), SourcePrincipals.Anyone);
        var dataset = await SharedDatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix });
        var link = await ConnectorsApiHost.LinkAsync(owner, source, dataset, autoParse: true);
        await ConnectorsApiHost.RunsAsync(owner, source, link, 1);
        var documents = await IngestedAsync(owner, dataset, 1);

        (await FoundAsync(reader, dataset)).Should().Equal(Id(documents, "shared.txt"));
        (documents[0].TryGetProperty("access", out var access) ? access.ValueKind : JsonValueKind.Null).Should().Be(JsonValueKind.Null, "the document is open");
    }

    private static async Task<string> SharedDatasetAsync(PrismRagClient owner)
    {
        var (status, body) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = $"Permissions {IdFactory.System.NewGuid():N}", embeddingModel = ConnectorsApiHost.EmbeddingModel, sharingScope = "workspace" });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetString()!;
    }

    private static async Task<List<JsonElement>> IngestedAsync(PrismRagClient owner, string dataset, int count)
    {
        var body = await ConnectorsApiHost.WaitForAsync(owner, $"api/v1/datasets/{dataset}/documents?limit=100",
            list => list.GetProperty("items").GetArrayLength() == count && list.GetProperty("items").EnumerateArray().All(document => document.GetProperty("activeGeneration").GetInt32() > 0),
            $"{count} documents ingested");
        return [.. body.GetProperty("items").EnumerateArray()];
    }

    // The documents of the chunks a retrieval as the caller finds for the question.
    private static async Task<List<string>> FoundAsync(PrismRagClient caller, string dataset)
    {
        var (status, body) = await ConnectorsApiHost.SendAsync(caller, HttpMethod.Post, "api/v1/retrieval", new { question = "zebra", datasets = new[] { dataset } });
        status.Should().Be(HttpStatusCode.OK, body.ToString());
        return [.. body.GetProperty("chunks").EnumerateArray().Select(chunk => chunk.GetProperty("document").GetString()!).Distinct()];
    }

    private static string Id(IEnumerable<JsonElement> documents, string name) =>
        documents.Single(document => document.GetProperty("name").GetString()!.EndsWith(name, StringComparison.Ordinal)).GetProperty("id").GetString()!;

    private static int Generation(IEnumerable<JsonElement> documents, string name) =>
        documents.Single(document => document.GetProperty("name").GetString()!.EndsWith(name, StringComparison.Ordinal)).GetProperty("activeGeneration").GetInt32();
}
