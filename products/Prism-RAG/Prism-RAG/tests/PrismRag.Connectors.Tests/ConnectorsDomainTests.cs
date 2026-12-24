using System.Text.Json;
using PrismRag.Abstractions.Connectors;
using PrismRag.Conformance;
using PrismRag.Connectors.Application;
using PrismRag.Connectors.Contracts;
using PrismRag.Connectors.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Connectors.Tests;

internal static class Domain
{
    public static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    public static readonly WorkspaceId Workspace = new(new Guid("0b5a6a1e-0000-4000-8000-000000000001"));

    public static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    public static DataSource Source(string json = """{"folder":"/docs"}""") =>
        DataSource.Create(new Guid("0b5a6a1e-0000-4000-8000-000000000002"), Workspace, new DataSourceRequest("Docs", FakeConnector.Id) { Settings = Json(json) }, Now).Value;

    public static IReadOnlyList<string> Fields(Error error) => [.. ((ValidationError)error).Errors.Keys];
}

/// <summary>A data source's rules (FR-CON-002): its name and settings, its connector, its credential and its states.</summary>
[Trait("Category", "Unit")]
public sealed class DataSourceTests
{
    [Fact]
    public void A_source__is_made_with_a_name_and_object_settings__and_keeps_its_connector()
    {
        var source = Domain.Source();
        (source.Name, source.ConnectorId, source.Status, source.Settings.GetProperty("folder").GetString()).Should().Be(("Docs", FakeConnector.Id, DataSourceStatuses.Active, "/docs"));

        var blank = DataSource.Create(Guid.Empty, Domain.Workspace, new DataSourceRequest(" ", FakeConnector.Id), Domain.Now);
        var tooLong = DataSource.Create(Guid.Empty, Domain.Workspace, new DataSourceRequest(new string('n', DataSource.MaximumNameLength + 1), FakeConnector.Id), Domain.Now);
        var array = DataSource.Create(Guid.Empty, Domain.Workspace, new DataSourceRequest("Docs", FakeConnector.Id) { Settings = Domain.Json("[1]") }, Domain.Now);
        var none = DataSource.Create(Guid.Empty, Domain.Workspace, new DataSourceRequest("Docs", $" {FakeConnector.Id} "), Domain.Now).Value;
        var other = source.Replace(new DataSourceRequest("Docs", "other"), Domain.Now);
        var renamed = source.Replace(new DataSourceRequest("Handbook", FakeConnector.Id) { Settings = Domain.Json("""{"folder":"/handbook"}""") }, Domain.Now.AddHours(1));

        Domain.Fields(blank.Error).Should().Equal("name");
        Domain.Fields(tooLong.Error).Should().Equal("name");
        Domain.Fields(array.Error).Should().Equal("settings");
        array.Error.Code.Should().Be(ConnectorErrors.DataSourceInvalid);
        (none.ConnectorId, none.Settings.ValueKind, none.Credential()).Should().Be((FakeConnector.Id, JsonValueKind.Object, null));
        Domain.Fields(other.Error).Should().Equal("connectorId");
        Domain.Fields(source.Replace(new DataSourceRequest("Docs", null!), Domain.Now).Error).Should().Equal("connectorId");
        Domain.Fields(DataSource.Create(Guid.Empty, Domain.Workspace, new DataSourceRequest(null!, FakeConnector.Id), Domain.Now).Error).Should().Equal("name");
        renamed.IsSuccess.Should().BeTrue();
        (source.Name, source.Settings.GetProperty("folder").GetString(), source.UpdatedAt).Should().Be(("Handbook", "/handbook", Domain.Now.AddHours(1)));
    }

    [Fact]
    public void A_credential__is_kept_by_reference__given_to_the_connector__and_never_shown()
    {
        var source = Domain.Source();
        source.BeginOAuth(new OAuthPending("state", "verifier", new Uri("https://api.example/cb"), null, Domain.Now), Domain.Now);
        source.RequireAuthorization(Domain.Now);

        source.KeepCredential(ConnectorAuthMethod.OAuth, "secret-ref", Domain.Now.AddHours(1), "dana@example.com", Domain.Now);
        var config = source.Config();
        var dto = source.ToDto();

        (source.OAuthPending, source.Status).Should().Be((null, DataSourceStatuses.Active), "a credential ends the flow and the need to sign in");
        config.Credential!.Method.Should().Be(ConnectorAuthMethod.OAuth);
        config.Credential.Secret.Value.Should().Be("secret-ref");
        (config.Credential.ExpiresAt, config.Credential.Account).Should().Be((Domain.Now.AddHours(1), "dana@example.com"));
        (dto.AuthMethod, dto.HasCredential, dto.Account).Should().Be(("oauth", true, "dana@example.com"));
        JsonSerializer.Serialize(dto).Should().NotContain("secret-ref");

        source.KeepCredential(ConnectorAuthMethod.ApiKey, "other-ref", null, null, Domain.Now);
        source.Account.Should().Be("dana@example.com", "a credential without an account keeps the one known");
    }

    [Fact]
    public void A_source__is_paused_and_resumed__but_one_that_needs_authorisation_stays_so()
    {
        var source = Domain.Source();

        source.Pause(paused: true, Domain.Now);
        var paused = source.Status;
        source.Pause(paused: false, Domain.Now);
        var resumed = source.Status;
        source.RequireAuthorization(Domain.Now);
        source.Pause(paused: false, Domain.Now);

        (paused, resumed, source.Status).Should().Be((DataSourceStatuses.Paused, DataSourceStatuses.Active, DataSourceStatuses.NeedsAuthorization));
        source.BeginOAuth(new OAuthPending("s", "v", new Uri("https://api.example/cb"), null, Domain.Now), Domain.Now);
        source.EndOAuth(Domain.Now);
        source.OAuthPending.Should().BeNull();
    }

    [Theory]
    [InlineData(ConnectorAuthMethod.ApiKey, "api_key")]
    [InlineData(ConnectorAuthMethod.Basic, "basic")]
    [InlineData(ConnectorAuthMethod.OAuth, "oauth")]
    [InlineData(ConnectorAuthMethod.ServiceAccount, "service_account")]
    public void A_way_to_sign_in__has_a_wire_name_both_ways(ConnectorAuthMethod method, string wire)
    {
        DataSource.Wire(method).Should().Be(wire);
        DataSource.Method(wire).Should().Be(method);
    }

    [Fact]
    public void No_sign_in_or_an_unknown_one__has_no_method()
    {
        DataSource.Wire(ConnectorAuthMethod.None).Should().Be("none");
        DataSource.Method("none").Should().BeNull();
        DataSource.Method("password").Should().BeNull();
    }

    [Fact]
    public void Settings__are_checked_against_the_connector_s_schema()
    {
        var connector = new FakeConnector(new FakeSourceProtocol());

        ConnectorCatalog.SchemaProblems(connector, Domain.Json("""{"folder":"/docs"}""")).Should().BeEmpty();
        ConnectorCatalog.SchemaProblems(connector, Domain.Json($$"""{"folder":"{{new string('f', 201)}}"}""")).Should().ContainSingle().Which.Key.Should().Be("settings");
        ConnectorCatalog.SchemaProblems(connector, Domain.Json("""{"folder":7}""")).Should().NotBeEmpty();
    }

    [Fact]
    public void A_credential_request__is_read_by_the_method_the_connector_signs_in_with()
    {
        var connector = new FakeConnector(new FakeSourceProtocol());

        var key = DataSourceCredentials.Read(new DataSourceCredentialRequest("api_key") { Secret = " k-1 " }, connector);
        var oauth = DataSourceCredentials.Read(new DataSourceCredentialRequest("oauth"), connector);
        var unknown = DataSourceCredentials.Read(new DataSourceCredentialRequest("password"), connector);
        var basic = DataSourceCredentials.Read(new DataSourceCredentialRequest("basic") { Username = "u", Password = "p" }, connector);
        var empty = DataSourceCredentials.Read(new DataSourceCredentialRequest("api_key"), connector);

        key.Value.Should().Be((ConnectorAuthMethod.ApiKey, "k-1"));
        Domain.Fields(oauth.Error).Should().Equal("credential.method");
        Domain.Fields(unknown.Error).Should().Equal("credential.method");
        Domain.Fields(basic.Error).Should().Equal(["credential.method"], "the fake connector does not sign in with a user name");
        Domain.Fields(empty.Error).Should().Equal("credential.secret");
        DataSourceCredentials.NameOf(new Guid("0b5a6a1e-0000-4000-8000-000000000002")).Should().Be("data-source/0b5a6a1e000040008000000000000002");
    }

    [Fact]
    public void A_user_name_and_password__are_kept_together_for_a_connector_that_signs_in_with_them()
    {
        var connector = new BasicConnector();

        var basic = DataSourceCredentials.Read(new DataSourceCredentialRequest("basic") { Username = "dana", Password = "pa55" }, connector);
        var half = DataSourceCredentials.Read(new DataSourceCredentialRequest("basic") { Username = "dana" }, connector);

        basic.Value.Method.Should().Be(ConnectorAuthMethod.Basic);
        Domain.Json(basic.Value.Value).GetProperty("username").GetString().Should().Be("dana");
        Domain.Fields(half.Error).Should().Equal("credential");
    }

    [Fact]
    public void The_catalogue__describes_each_connector_with_its_ways_to_sign_in_and_capabilities()
    {
        var catalog = new ConnectorCatalog([new FakeConnector(new FakeSourceProtocol()), new BasicConnector()]);

        var listed = catalog.List();

        listed.Select(connector => connector.Id).Should().Equal("basic", FakeConnector.Id);
        var fake = listed[1];
        fake.AuthMethods.Should().Equal("none", "api_key", "oauth");
        fake.Capabilities.Should().Equal("incremental_cursor", "deletion_detection", "permissions");
        listed[0].Capabilities.Should().Equal("permissions");
        catalog.Find($" {FakeConnector.Id} ").Should().NotBeNull();
        catalog.Find("missing").Should().BeNull();
    }

    private sealed class BasicConnector : IDataSourceConnector
    {
        public ConnectorDescriptor Descriptor { get; } = new()
        {
            Id = "basic",
            DisplayName = "Basic",
            AuthMethods = [ConnectorAuthMethod.Basic],
            Capabilities = ConnectorCapabilities.Permissions,
        };

        public Task<Abstractions.Common.ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken) => throw new NotSupportedException();

        public IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

/// <summary>A link's rules (FR-CON-003): its dataset, scope and schedules, and the settings it gives the connector.</summary>
[Trait("Category", "Unit")]
public sealed class LinkTests
{
    private static readonly DatasetId _dataset = new(new Guid("0b5a6a1e-0000-4000-8000-000000000003"));

    [Fact]
    public void A_link__takes_its_defaults__and_schedules_its_first_sync_and_prune()
    {
        var link = new Link();

        var invalid = Link.Apply(link, new LinkRequest(_dataset), Domain.Now);

        invalid.Should().BeNull();
        (link.Schedule, link.PruneSchedule, link.AutoParse, link.AllowLargeDeletions, link.TimeZone, link.Scope).Should().Be(("30m", "1d", true, false, null, null));
        (link.NextSyncAt, link.NextPruneAt).Should().Be((Domain.Now.AddMinutes(30), Domain.Now.AddDays(1)));
    }

    [Fact]
    public void A_link__refuses_a_missing_dataset__a_bad_schedule__an_unknown_zone__and_a_scope_that_is_not_an_object()
    {
        var link = new Link();

        var invalid = Link.Apply(link, new LinkRequest(default) { Schedule = "1m", PruneSchedule = "not a schedule", Scope = Domain.Json("[1]") }, Domain.Now);
        var zone = Link.Apply(link, new LinkRequest(_dataset) { TimeZone = "Mars/Olympus" }, Domain.Now);

        invalid!.Code.Should().Be(ConnectorErrors.LinkInvalid);
        Domain.Fields(invalid).Should().BeEquivalentTo("dataset", "schedule", "pruneSchedule", "scope");
        Domain.Fields(zone!).Should().BeEquivalentTo("schedule", "pruneSchedule");
        link.DatasetId.IsEmpty.Should().BeTrue("a refused request changes nothing");
    }

    [Fact]
    public void A_scope__is_given_to_the_connector_under_scope__with_the_source_s_settings()
    {
        var link = new Link();
        Link.Apply(link, new LinkRequest(_dataset) { Scope = Domain.Json("""{"path":"/handbook"}"""), AutoParse = false, AllowLargeDeletions = true }, Domain.Now).Should().BeNull();

        var merged = link.Settings(Domain.Json("""{"folder":"/docs","scope":"ignored"}"""));
        var unscoped = new Link().Settings(Domain.Json("""{"folder":"/docs"}"""));
        var fromNothing = link.Settings(default);

        merged.GetProperty("folder").GetString().Should().Be("/docs");
        merged.GetProperty("scope").GetProperty("path").GetString().Should().Be("/handbook");
        unscoped.TryGetProperty("scope", out _).Should().BeFalse();
        fromNothing.GetProperty("scope").GetProperty("path").GetString().Should().Be("/handbook");
        (link.AutoParse, link.AllowLargeDeletions).Should().Be((false, true));
        link.ToDto(3).Items.Should().Be(3);
    }

    [Theory]
    [InlineData("5m", 5)]
    [InlineData("2h", 120)]
    [InlineData("1d", 1440)]
    [InlineData(" 45m ", 45)]
    public void An_interval__is_minutes_hours_or_days(string schedule, int minutes)
    {
        SyncSchedule.Parse(schedule, null).Value.Next(Domain.Now).Should().Be(Domain.Now.AddMinutes(minutes));
    }

    [Theory]
    [InlineData("4m")]
    [InlineData("0h")]
    [InlineData("every day")]
    [InlineData("* * *")]
    [InlineData("m")]
    [InlineData("x5m")]
    [InlineData("5x")]
    [InlineData("99999999999d")]
    public void A_schedule__more_often_than_five_minutes_or_not_cron__is_refused(string schedule)
    {
        SyncSchedule.Parse(schedule, null).Error.Code.Should().Be(ConnectorErrors.LinkInvalid);
    }

    [Fact]
    public void A_cron_schedule__runs_at_its_time_in_its_zone()
    {
        // Friday 3 July 2026: the next weekday at 09:00 in London is Monday at 08:00 UTC, in summer time.
        var summer = new DateTimeOffset(2026, 7, 3, 10, 0, 0, TimeSpan.Zero);

        var london = SyncSchedule.Parse("0 9 * * 1-5", "Europe/London").Value;
        var utc = SyncSchedule.Parse("0 9 * * 1-5", null).Value;

        london.Next(summer).Should().Be(new DateTimeOffset(2026, 7, 6, 8, 0, 0, TimeSpan.Zero));
        utc.Next(summer).Should().Be(new DateTimeOffset(2026, 7, 6, 9, 0, 0, TimeSpan.Zero));
        london.Next(Domain.Now).Should().Be(new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero), "in winter London is on UTC");
    }

    [Fact]
    public void A_cron_schedule_that_never_comes_again__is_put_a_year_off()
    {
        SyncSchedule.Parse("0 0 30 2 *", null).Value.Next(Domain.Now).Should().Be(Domain.Now.AddDays(365));
    }
}

/// <summary>The change detection of a sync (FR-CON-006): new, changed, unchanged.</summary>
[Trait("Category", "Unit")]
public sealed class FingerprintComparerTests
{
    private static SourceItem Item(string? version = null, DateTimeOffset? modified = null, long? length = null) =>
        new(new SourceItemRef("a", version, modified), "a.txt") { Length = length };

    private static SourceItemRecord Known(string? fingerprint) => new() { ExternalId = "a", Fingerprint = fingerprint };

    [Fact]
    public void An_item_the_link_has_not_seen__is_new()
    {
        FingerprintComparer.Decide(Item("1"), null).Should().Be(ItemDecision.New);
    }

    [Fact]
    public void An_item_with_the_version_kept__is_unchanged__and_another_version_is_changed()
    {
        FingerprintComparer.Fingerprint(Item("7")).Should().Be("v:7");
        FingerprintComparer.Decide(Item("7"), Known("v:7")).Should().Be(ItemDecision.Unchanged);
        FingerprintComparer.Decide(Item("8"), Known("v:7")).Should().Be(ItemDecision.Changed);
    }

    [Fact]
    public void Without_a_version__the_modification_time_and_size_are_compared()
    {
        var fingerprint = FingerprintComparer.Fingerprint(Item(modified: Domain.Now, length: 10));

        FingerprintComparer.Decide(Item(modified: Domain.Now, length: 10), Known(fingerprint)).Should().Be(ItemDecision.Unchanged);
        FingerprintComparer.Decide(Item(modified: Domain.Now, length: 11), Known(fingerprint)).Should().Be(ItemDecision.Changed);
        FingerprintComparer.Decide(Item(modified: Domain.Now.AddSeconds(1), length: 10), Known(fingerprint)).Should().Be(ItemDecision.Changed);
        FingerprintComparer.Fingerprint(Item(modified: Domain.Now)).Should().EndWith(":-");
    }

    [Fact]
    public void A_missing_fingerprint__is_treated_as_changed()
    {
        FingerprintComparer.Fingerprint(Item()).Should().BeNull();
        FingerprintComparer.Decide(Item(), Known(null)).Should().Be(ItemDecision.Changed, "an item without a fingerprint is always fetched again");
        FingerprintComparer.Decide(Item("1"), Known(null)).Should().Be(ItemDecision.Changed, "a rebuild clears the fingerprints kept");
    }

    [Theory]
    [InlineData("report", "application/pdf", "report.pdf")]
    [InlineData("report.docx", "application/pdf", "report.docx")]
    [InlineData("notes", "text/plain; charset=utf-8", "notes.txt")]
    [InlineData("blob", "application/octet-stream", "blob")]
    [InlineData("blob", null, "blob")]
    [InlineData(" ", "text/markdown", "a.md")]
    public void A_document__is_named_after_its_item__with_the_extension_of_its_type(string name, string? mediaType, string expected)
    {
        SyncJobHandler.NameOf(new SourceItem(new SourceItemRef("a"), name) { MediaType = mediaType }).Should().Be(expected);
    }

    [Fact]
    public void A_document_s_metadata__is_the_source_s__with_its_path_and_the_time_it_changed()
    {
        var item = new SourceItem(new SourceItemRef("a", ModifiedAt: Domain.Now), "a") { Path = "/docs", Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["author"] = "dana" } };

        var metadata = SyncJobHandler.MetadataOf(item);
        var bare = SyncJobHandler.MetadataOf(new SourceItem(new SourceItemRef("b"), "b"));

        metadata.Should().BeEquivalentTo(new Dictionary<string, string> { ["author"] = "dana", ["source_path"] = "/docs", ["source_modified_at"] = "2026-12-04T10:00:00.0000000+00:00" });
        bare.Should().BeEmpty();
    }
}

/// <summary>The end of a sync, published for the outbound webhooks (FR-API-040).</summary>
[Trait("Category", "Unit")]
public sealed class SyncRunEventTests
{
    [Fact]
    public void The_end_of_a_run__is_published_with_its_link__outcome_and_counters__once()
    {
        var link = new Link { Id = IdFactory.System.NewGuid(), WorkspaceId = Domain.Workspace, DataSourceId = IdFactory.System.NewGuid(), DatasetId = DatasetId.New() };
        var run = new SyncRun { Id = IdFactory.System.NewGuid(), WorkspaceId = Domain.Workspace, LinkId = link.Id, Status = SyncRunStatuses.Failed, Counters = new SyncCounters(1, 0, 0, 2, 1), Error = "The source refused the credential." };

        run.Ended(link, Domain.Now);
        var taken = run.TakeDomainEvents();
        var published = new Infrastructure.ConnectorsEventMapper().Map(taken.Should().ContainSingle().Subject).Should().ContainSingle().Subject;

        run.DomainEvents.Should().BeEmpty();
        published.Type.Should().Be(SyncCompleted.EventType);
        published.Payload.Should().Be(new SyncCompleted(Domain.Workspace, link.DataSourceId, link.Id, link.DatasetId, run.Id, SyncRunKinds.Sync, SyncRunStatuses.Failed, run.Counters, run.Error));
    }
}
