using System.Net;
using System.Text.Json;
using PrismRag.Conformance;
using PrismRag.Connectors.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Connectors.Tests;

/// <summary>
/// The data source routes (FR-CON-001…004): the catalogue, a source created, read, changed, tested (saved or not) with a
/// specific reason for a failure, and deleted; its credential never shown; its links; and only the workspace's owners
/// and admins reaching them, within their workspace (FR-ID-020).
/// </summary>
[Trait("Category", "Component")]
public sealed class DataSourceEndpointsTests(ConnectorsApiHost host) : IClassFixture<ConnectorsApiHost>
{
    // A source's name is its workspace's own (C7.1), and the tests share the team workspace: each test names its own.
    private string SourceName { get; } = $"Fake {IdFactory.System.NewGuid():N}";

    private const string Key = "key-of-the-fake-source";

    [Fact]
    public async Task A_source__is_created_with_a_key__read_without_it__changed__tested__and_deleted_with_its_links()
    {
        using var owner = await host.OwnerAsync();
        var (listed, connectors) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/connectors");

        var (created, source) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/data-sources", new { name = SourceName, connectorId = FakeConnector.Id, settings = new { prefix = "p/" }, credential = new { method = "api_key", secret = Key } });
        var id = source.GetProperty("id").GetString()!;
        var (read, again) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{id}");
        var (_, all) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/data-sources");
        var (changed, renamed) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/data-sources/{id}", new { name = "Renamed", connectorId = FakeConnector.Id, settings = new { prefix = "q/" } });
        var (tested, test) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{id}:test");

        listed.Should().Be(HttpStatusCode.OK);
        var fake = connectors.EnumerateArray().Should().ContainSingle(connector => connector.GetProperty("id").GetString() == FakeConnector.Id).Subject;
        fake.GetProperty("configSchema").GetProperty("type").GetString().Should().Be("object");
        created.Should().Be(HttpStatusCode.Created, source.ToString());
        (source.GetProperty("authMethod").GetString(), source.GetProperty("hasCredential").GetBoolean(), source.GetProperty("status").GetString()).Should().Be(("api_key", true, "active"));
        foreach (var shown in new[] { source, again, all, renamed })
        {
            shown.ToString().Should().NotContain(Key, "a credential is never shown");
        }

        read.Should().Be(HttpStatusCode.OK);
        all.EnumerateArray().Should().Contain(candidate => candidate.GetProperty("id").GetString() == id);
        (changed, renamed.GetProperty("name").GetString(), renamed.GetProperty("settings").GetProperty("prefix").GetString()).Should().Be((HttpStatusCode.OK, "Renamed", "q/"));
        renamed.GetProperty("hasCredential").GetBoolean().Should().BeTrue("a change that gives no credential keeps the one kept");
        (tested, test.GetProperty("valid").GetBoolean()).Should().Be((HttpStatusCode.OK, true), test.ToString());

        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var link = await ConnectorsApiHost.LinkAsync(owner, id, dataset);
        var (linksRead, links) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{id}/links");
        var (deleted, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/data-sources/{id}");
        var (gone, problem) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{id}");
        var (linkGone, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{id}/links/{link}/runs");

        (linksRead, links.GetArrayLength()).Should().Be((HttpStatusCode.OK, 1));
        deleted.Should().Be(HttpStatusCode.NoContent);
        (gone, problem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.NotFound, ConnectorErrors.DataSourceNotFound));
        linkGone.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_test__reports_what_is_wrong__the_settings__the_credential__or_the_source()
    {
        using var owner = await host.OwnerAsync();

        var (_, schema) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/data-sources:test", new { name = SourceName, connectorId = FakeConnector.Id, settings = new { prefix = 7 } });
        host.Source.AcceptedToken = "another key";
        var (_, refused) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/data-sources:test", new { name = SourceName, connectorId = FakeConnector.Id, credential = new { method = "api_key", secret = Key } });
        host.Source.AcceptedToken = null;
        host.Source.ThrottleNext = TimeSpan.FromSeconds(1);
        var (_, unreachable) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/data-sources:test", new { name = SourceName, connectorId = FakeConnector.Id });
        var (_, valid) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/data-sources:test", new { name = SourceName, connectorId = FakeConnector.Id, credential = new { method = "api_key", secret = Key } });
        var (unknown, unknownProblem) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/data-sources:test", new { name = SourceName, connectorId = "missing" });
        var (badMethod, methodProblem) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/data-sources:test", new { name = SourceName, connectorId = FakeConnector.Id, credential = new { method = "basic", username = "u", password = "p" } });
        var (noName, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/data-sources:test", new { name = "", connectorId = FakeConnector.Id });

        schema.GetProperty("valid").GetBoolean().Should().BeFalse(schema.ToString());
        Problems(schema).Should().ContainSingle().Which.Should().Contain("prefix");
        refused.GetProperty("valid").GetBoolean().Should().BeFalse();
        Problems(refused).Should().ContainSingle().Which.Should().StartWith("The source refused the credential");
        Problems(unreachable).Should().ContainSingle().Which.Should().StartWith("The source could not be reached");
        valid.GetProperty("valid").GetBoolean().Should().BeTrue();
        (unknown, unknownProblem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, ConnectorErrors.ConnectorUnknown));
        (badMethod, methodProblem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, ConnectorErrors.DataSourceInvalid));
        noName.Should().Be(HttpStatusCode.BadRequest);
        (await host.ScalarAsync("SELECT count(*) FROM data_sources WHERE name = '" + SourceName + "' AND connector_id = 'missing'")).Should().Be(0L, "a test saves nothing");
    }

    [Fact]
    public async Task A_source_or_link__is_refused_when_it_is_not_valid()
    {
        using var owner = await host.OwnerAsync();
        var (badSettings, settingsProblem) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/data-sources", new { name = SourceName, connectorId = FakeConnector.Id, settings = new { folder = new string('f', 201) } });
        var (unknown, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/data-sources", new { name = SourceName, connectorId = "missing" });
        var id = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix = ConnectorsApiHost.Prefix() });
        var (otherConnector, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/data-sources/{id}", new { name = SourceName, connectorId = "other" });
        var (badCredential, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/data-sources/{id}", new { name = SourceName, connectorId = FakeConnector.Id, credential = new { method = "api_key" } });
        var (badUpdateSettings, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/data-sources/{id}", new { name = SourceName, connectorId = FakeConnector.Id, settings = new { incremental = "yes" } });

        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var (noDataset, datasetProblem) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{id}/links", new { dataset = DatasetId.New().ToString() });
        var (badSchedule, scheduleProblem) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{id}/links", new { dataset, schedule = "1m" });
        var link = await ConnectorsApiHost.LinkAsync(owner, id, dataset);
        var (rescheduled, cron) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/data-sources/{id}/links/{link}", new { dataset, schedule = "0 6 * * *", timeZone = "Europe/London", autoParse = false });
        var (moved, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/data-sources/{id}/links/{link}", new { dataset = await ConnectorsApiHost.DatasetAsync(owner) });
        var (badZone, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/data-sources/{id}/links/{link}", new { dataset, timeZone = "Mars/Olympus" });
        var (missingLink, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{id}/links/{IdFactory.System.NewGuid()}:sync");
        var (unlinked, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/data-sources/{id}/links/{link}");
        var (unlinkedAgain, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/data-sources/{id}/links/{link}");

        (badSettings, settingsProblem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, ConnectorErrors.DataSourceInvalid));
        unknown.Should().Be(HttpStatusCode.BadRequest);
        (otherConnector, badCredential, badUpdateSettings).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest));
        (noDataset, datasetProblem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, ConnectorErrors.LinkInvalid));
        (badSchedule, scheduleProblem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, ConnectorErrors.LinkInvalid));
        rescheduled.Should().Be(HttpStatusCode.OK, cron.ToString());
        (cron.GetProperty("schedule").GetString(), cron.GetProperty("timeZone").GetString(), cron.GetProperty("autoParse").GetBoolean()).Should().Be(("0 6 * * *", "Europe/London", false));
        cron.GetProperty("nextSyncAt").GetDateTimeOffset().Should().BeAfter(TimeProvider.System.GetUtcNow());
        (moved, badZone).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest));
        (missingLink, unlinked, unlinkedAgain).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.NoContent, HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task Only_the_workspace_s_owners_and_admins__manage_its_sources__and_only_in_their_workspace()
    {
        using var owner = await host.OwnerAsync();
        var id = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix = ConnectorsApiHost.Prefix() });
        using var admin = await host.MemberAsync("admin");
        using var editor = await host.MemberAsync("editor");

        var (adminRead, _) = await ConnectorsApiHost.SendAsync(admin, HttpMethod.Get, $"api/v1/data-sources/{id}");
        var (editorRead, _) = await ConnectorsApiHost.SendAsync(editor, HttpMethod.Get, $"api/v1/data-sources/{id}");
        var (editorList, _) = await ConnectorsApiHost.SendAsync(editor, HttpMethod.Get, "api/v1/data-sources");
        var (editorCreate, _) = await ConnectorsApiHost.SendAsync(editor, HttpMethod.Post, "api/v1/data-sources", new { name = SourceName, connectorId = FakeConnector.Id });
        var (editorCatalogue, _) = await ConnectorsApiHost.SendAsync(editor, HttpMethod.Get, "api/v1/connectors");

        // The owner's own workspace does not hold the team's sources.
        using var elsewhere = await host.SignedInAsync(ConnectorsApiHost.Email);
        var personal = host.Host.Identities.CreateTenant(host.Host.Identities[ConnectorsApiHost.Email]);
        elsewhere.Workspace = personal;
        var (otherRead, _) = await ConnectorsApiHost.SendAsync(elsewhere, HttpMethod.Get, $"api/v1/data-sources/{id}");
        var (otherDelete, _) = await ConnectorsApiHost.SendAsync(elsewhere, HttpMethod.Delete, $"api/v1/data-sources/{id}");
        var (_, otherList) = await ConnectorsApiHost.SendAsync(elsewhere, HttpMethod.Get, "api/v1/data-sources");

        adminRead.Should().Be(HttpStatusCode.OK);
        (editorRead, editorList, editorCreate).Should().Be((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden));
        editorCatalogue.Should().Be(HttpStatusCode.OK, "every member reads which connectors there are");
        (otherRead, otherDelete).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.NotFound));
        otherList.EnumerateArray().Should().NotContain(candidate => candidate.GetProperty("id").GetString() == id);
    }

    [Fact]
    public async Task An_unknown_connector__settings_against_its_schema__and_a_connector_gone_since__are_refused()
    {
        using var owner = await host.OwnerAsync();

        var (unknown, unknownProblem) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/data-sources", new { name = "None", connectorId = "connector.none", settings = new { } });
        var (tested, test) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/data-sources:test", new { name = "Bad", connectorId = FakeConnector.Id, settings = new { prefix = 5 } });
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix = ConnectorsApiHost.Prefix() });
        await host.ScalarAsync($"UPDATE data_sources SET connector_id = 'connector.gone' WHERE id = '{source}'");
        var (gone, goneProblem) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/data-sources/{source}", new { name = SourceName, connectorId = FakeConnector.Id, settings = new { prefix = "p/" } });

        (unknown, unknownProblem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, ConnectorErrors.ConnectorUnknown));
        (tested, test.GetProperty("valid").GetBoolean()).Should().Be((HttpStatusCode.OK, false));
        test.GetProperty("problems").GetArrayLength().Should().BePositive();
        (gone, goneProblem.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, ConnectorErrors.ConnectorUnknown));
    }

    [Fact]
    public async Task A_dataset__lists_its_links_and_is_linked_from_its_own_side()
    {
        using var owner = await host.OwnerAsync();
        using var editor = await host.MemberAsync("editor");
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix = ConnectorsApiHost.Prefix() }, name: SourceName);

        var (created, link) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}/data-sources", new { dataSource = source, schedule = "2h", autoParse = false });
        var (listed, links) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/data-sources");
        var (badDataset, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/datasets/not-a-dataset/data-sources");
        var (badCreate, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/datasets/not-a-dataset/data-sources", new { dataSource = source });
        var (missingSource, _) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{dataset}/data-sources", new { dataSource = IdFactory.System.NewGuid() });
        var (forbidden, _) = await ConnectorsApiHost.SendAsync(editor, HttpMethod.Get, $"api/v1/datasets/{dataset}/data-sources");
        var unknownDataset = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{DatasetId.New()}/data-sources");

        created.Should().Be(HttpStatusCode.Created, link.ToString());
        (link.GetProperty("dataSource").GetString(), link.GetProperty("schedule").GetString(), link.GetProperty("autoParse").GetBoolean()).Should().Be((source, "2h", false));
        listed.Should().Be(HttpStatusCode.OK);
        var only = links.EnumerateArray().Should().ContainSingle().Subject;
        (only.GetProperty("id").GetString(), only.GetProperty("dataSourceName").GetString()).Should().Be((link.GetProperty("id").GetString(), SourceName));
        (badDataset, badCreate, missingSource, forbidden).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.NotFound, HttpStatusCode.Forbidden));
        unknownDataset.Status.Should().Be(HttpStatusCode.NotFound, "a dataset that is not the workspace's lists nothing");
    }

    private static List<string> Problems(JsonElement test) => [.. test.GetProperty("problems").EnumerateArray().Select(problem => problem.GetString()!)];
}
