using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conformance;

/// <summary>
/// The fixture of <c>TCK-CONNECTOR</c>: the connector under test, its settings, and a source the kit can change, an
/// emulator in a container, a recorded protocol, or the in-memory <see cref="FakeSourceProtocol"/>.
/// </summary>
public abstract class ConnectorFixture : ConformanceFixture
{
    /// <summary>The connector under test.</summary>
    public abstract IDataSourceConnector Connector { get; }

    /// <summary>The settings and credential the connector reads the source with.</summary>
    public abstract ConnectorConfig Config { get; }

    /// <summary>Adds an item with the content given to the source.</summary>
    public abstract Task AddAsync(string externalId, string content, CancellationToken cancellationToken);

    /// <summary>Gives an item of the source new content.</summary>
    public abstract Task ChangeAsync(string externalId, string content, CancellationToken cancellationToken);

    /// <summary>Deletes an item from the source.</summary>
    public abstract Task DeleteAsync(string externalId, CancellationToken cancellationToken);

    /// <summary>Makes the source ask the next call to wait; false when the fixture cannot, and the case is skipped.</summary>
    public virtual Task<bool> ThrottleNextAsync(CancellationToken cancellationToken) => Task.FromResult(false);

    /// <summary>The external id the connector gives an item the kit added under an id; the id itself unless the source names items otherwise, as a site names its pages by address.</summary>
    public virtual string ExternalIdOf(string id) => id;

    /// <summary>The credential of an OAuth connector that the kit renews; null when the connector does not sign in with OAuth.</summary>
    public virtual ConnectorCredential? RenewableCredential => null;
}

/// <summary>
/// <c>TCK-CONNECTOR</c> (design document 03, section 10; design document 05, section 14): what every data source connector
/// must do. A full load yields every item with its content; a sync from the last checkpoint yields what changed since; a
/// sync from any checkpoint of a run yields every item after it, so a run resumed there misses nothing; a snapshot lists
/// exactly what the source holds; a connector that detects deletions reports them; a source that asks to wait is a
/// <see cref="ThrottledPortException"/> with the time to wait; and an OAuth credential is renewed to a later expiry.
/// </summary>
public abstract class ConnectorConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : ConnectorFixture
{
    private IDataSourceConnector Connector => Fixture.Connector;

    [Fact]
    public void The_descriptor__names_the_connector__how_it_signs_in__and_an_object_schema()
    {
        var descriptor = Connector.Descriptor;

        descriptor.Id.Should().MatchRegex("^[a-z0-9]+([.-][a-z0-9]+)*$");
        descriptor.DisplayName.Should().NotBeNullOrWhiteSpace();
        descriptor.AuthMethods.Should().NotBeEmpty();
        descriptor.ConfigSchema.Root.GetProperty("type").GetString().Should().Be("object");
    }

    [Fact]
    public async Task The_settings__are_valid__and_the_source_answers_with_them()
    {
        var outcome = await Connector.ValidateAsync(Fixture.Config, Cancellation);

        outcome.IsValid.Should().BeTrue(string.Join("; ", outcome.Issues.Select(issue => $"{issue.Field}: {issue.Message}")));
    }

    [Fact]
    public async Task Permissions__an_item_reports__are_in_the_source_forms_and_only_from_a_connector_that_declares_them()
    {
        var ids = await AddAsync("acl", 2);

        var (items, _) = await SyncAsync(null);

        var external = ids.Select(Fixture.ExternalIdOf).ToHashSet(StringComparer.Ordinal);
        var principals = items.Where(item => external.Contains(item.Reference.ExternalId)).SelectMany(item => item.AllowedPrincipals).ToList();
        if (!Connector.Descriptor.Capabilities.HasFlag(ConnectorCapabilities.Permissions))
        {
            principals.Should().BeEmpty("a connector reports who may read an item only when it declares that it does (FR-CON-011)");
            return;
        }

        principals.Should().OnlyContain(principal => principal == SourcePrincipals.Anyone
            || (principal.StartsWith(SourcePrincipals.UserPrefix, StringComparison.Ordinal) && principal.Length > SourcePrincipals.UserPrefix.Length && principal == principal.Trim())
            || (principal.StartsWith(SourcePrincipals.GroupPrefix, StringComparison.Ordinal) && principal.Length > SourcePrincipals.GroupPrefix.Length)
            || (principal.StartsWith(SourcePrincipals.DomainPrefix, StringComparison.Ordinal) && principal.Length > SourcePrincipals.DomainPrefix.Length));
    }

    [Fact]
    public async Task A_full_load__yields_every_item__and_each_one_s_content()
    {
        var ids = await AddAsync("full", 5);

        var (items, _) = await SyncAsync(null);

        var external = ids.ToDictionary(Fixture.ExternalIdOf, id => id, StringComparer.Ordinal);
        var found = items.Where(item => !item.IsDeleted && external.ContainsKey(item.Reference.ExternalId)).ToList();
        found.Select(item => item.Reference.ExternalId).Distinct().Should().BeEquivalentTo(external.Keys);
        foreach (var item in found)
        {
            await using var content = await Connector.FetchAsync(Fixture.Config, item.Reference, Cancellation);
            using var reader = new StreamReader(content);
            // A connector may give an item's content within a document of its own, as a page's HTML or Markdown.
            (await reader.ReadToEndAsync(Cancellation)).Should().Contain($"content of {external[item.Reference.ExternalId]}");
        }
    }

    [Fact]
    public async Task A_sync_from_the_last_checkpoint__yields_what_changed_since()
    {
        var ids = await AddAsync("incremental", 3);
        var (_, checkpoints) = await SyncAsync(null);
        var changed = ids[0];
        await Fixture.ChangeAsync(changed, "changed content", Cancellation);
        var added = $"incremental-new-{IdFactory.System.NewGuid():N}";
        await Fixture.AddAsync(added, $"content of {added}", Cancellation);

        var (items, _) = await SyncAsync(checkpoints.LastOrDefault());

        var seen = items.Select(item => item.Reference.ExternalId).ToList();
        seen.Should().Contain([Fixture.ExternalIdOf(changed), Fixture.ExternalIdOf(added)]);
        if (Connector.Descriptor.Capabilities.HasFlag(ConnectorCapabilities.IncrementalCursor))
        {
            seen.Should().NotContain(Fixture.ExternalIdOf(ids[1]), "an item that did not change is not given again by a connector with a cursor");
        }
    }

    [Fact]
    public async Task A_sync_resumed_from_any_checkpoint__misses_no_item_after_it()
    {
        var ids = await AddAsync("resume", 7);
        var batches = new List<(IReadOnlyList<string> Items, string? Checkpoint)>();
        await foreach (var batch in Connector.SyncAsync(new SyncRequest(Fixture.Config), Cancellation))
        {
            batches.Add(([.. batch.Items.Select(item => item.Reference.ExternalId)], batch.Checkpoint));
        }

        for (var at = 0; at < batches.Count; at++)
        {
            var before = batches.Take(at + 1).SelectMany(batch => batch.Items).ToHashSet(StringComparer.Ordinal);
            var (after, _) = await SyncAsync(batches[at].Checkpoint);
            var union = before.Union(after.Select(item => item.Reference.ExternalId)).ToHashSet(StringComparer.Ordinal);
            union.Should().Contain(ids.Select(Fixture.ExternalIdOf), $"a run resumed after batch {at + 1} misses nothing");
        }
    }

    [Fact]
    public async Task A_snapshot__lists_exactly_what_the_source_holds()
    {
        var ids = await AddAsync("snapshot", 4);
        await Fixture.DeleteAsync(ids[0], Cancellation);

        var listed = new List<string>();
        await foreach (var reference in Connector.EnumerateAsync(new SnapshotRequest(Fixture.Config), Cancellation))
        {
            listed.Add(reference.ExternalId);
        }

        listed.Should().Contain(ids.Skip(1).Select(Fixture.ExternalIdOf)).And.NotContain(Fixture.ExternalIdOf(ids[0])).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task A_deletion__is_reported_by_a_connector_that_detects_deletions()
    {
        if (!Connector.Descriptor.Capabilities.HasFlag(ConnectorCapabilities.DeletionDetection))
        {
            return;
        }

        var ids = await AddAsync("deletion", 2);
        var (_, checkpoints) = await SyncAsync(null);
        await Fixture.DeleteAsync(ids[0], Cancellation);

        var (items, _) = await SyncAsync(checkpoints.LastOrDefault());

        items.Should().Contain(item => item.Reference.ExternalId == Fixture.ExternalIdOf(ids[0]) && item.IsDeleted);
    }

    [Fact]
    public async Task A_source_that_asks_to_wait__is_a_throttled_failure_with_the_time_to_wait()
    {
        await AddAsync("throttle", 1);
        if (!await Fixture.ThrottleNextAsync(Cancellation))
        {
            return;
        }

        var syncing = async () => await SyncAsync(null);

        (await syncing.Should().ThrowAsync<ThrottledPortException>()).Which.RetryAfter.Should().BePositive();
    }

    [Fact]
    public async Task An_oauth_credential__is_renewed_to_a_later_expiry()
    {
        if (Connector is not IOAuthConnector oauth || Fixture.RenewableCredential is not { } credential)
        {
            return;
        }

        var renewed = await oauth.RefreshAsync(credential, Cancellation);

        renewed.Method.Should().Be(ConnectorAuthMethod.OAuth);
        renewed.ExpiresAt.Should().BeAfter(credential.ExpiresAt ?? DateTimeOffset.MinValue);
        renewed.Secret.IsEmpty.Should().BeFalse();
    }

    private async Task<List<string>> AddAsync(string stem, int count)
    {
        var ids = Enumerable.Range(0, count).Select(index => $"{stem}-{index}-{IdFactory.System.NewGuid():N}").ToList();
        foreach (var id in ids)
        {
            await Fixture.AddAsync(id, $"content of {id}", Cancellation);
        }

        return ids;
    }

    private async Task<(List<SourceItem> Items, List<string?> Checkpoints)> SyncAsync(string? checkpoint)
    {
        var items = new List<SourceItem>();
        var checkpoints = new List<string?>();
        await foreach (var batch in Connector.SyncAsync(new SyncRequest(Fixture.Config) { Checkpoint = checkpoint }, Cancellation))
        {
            items.AddRange(batch.Items);
            checkpoints.Add(batch.Checkpoint);
        }

        return (items, checkpoints);
    }
}

/// <summary>
/// A source in memory for the kit's self-test and the platform's own tests: items with their content, a version that
/// changes with it, and a log of changes and deletions a cursor reads from; it can ask the next call to wait, refuse a
/// token, and act as the authorisation server of an OAuth connector. It counts its fetches and token exchanges.
/// </summary>
public sealed class FakeSourceProtocol
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string Content, int Version, long Sequence, bool Deleted)> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> _permissions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _codes = new(StringComparer.Ordinal);
    private long _sequence;
    private int _fetches;
    private int _exchanges;
    private int _refreshes;

    /// <summary>How many items a batch holds.</summary>
    public int BatchSize { get; set; } = 3;

    /// <summary>When set, the next call is asked to wait this long.</summary>
    public TimeSpan? ThrottleNext { get; set; }

    /// <summary>The token the source accepts, replaced by each one it gives; any when null.</summary>
    public string? AcceptedToken { get; set; }

    /// <summary>Whether the grant was revoked, so that a renewal is refused.</summary>
    public bool Revoked { get; set; }

    /// <summary>When set, the batch of this number (from 1) of the next sync fails once, as a connection that drops does.</summary>
    public int? FailBeforeBatch { get; set; }

    /// <summary>The items whose fetch fails, as an item the source cannot give does.</summary>
    public ISet<string> FailFetchOf { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>When set, the next listing fails after this many items, once.</summary>
    public int? FailEnumerationAfter { get; set; }

    /// <summary>How long a token the source gives lasts.</summary>
    public TimeSpan TokenLifetime { get; set; } = TimeSpan.FromHours(1);

    /// <summary>The time the source tells; the real time unless a test sets its clock.</summary>
    public TimeProvider Clock { get; set; } = TimeProvider.System;

    public int Fetches => Volatile.Read(ref _fetches);

    public int Exchanges => Volatile.Read(ref _exchanges);

    public int Refreshes => Volatile.Read(ref _refreshes);

    public void Add(string id, string content)
    {
        lock (_gate)
        {
            _items[id] = (content, 1, ++_sequence, false);
        }
    }

    public void Change(string id, string content)
    {
        lock (_gate)
        {
            var item = _items[id];
            _items[id] = (content, item.Version + 1, ++_sequence, false);
        }
    }

    /// <summary>
    /// Changes who may read an item at the source (FR-CON-011), in the forms of <see cref="SourcePrincipals"/>: the change is
    /// logged for the cursor, and the item's version, which follows its content, stays.
    /// </summary>
    public void Permit(string id, params string[] principals)
    {
        lock (_gate)
        {
            var item = _items[id];
            _items[id] = item with { Sequence = ++_sequence };
            _permissions[id] = [.. principals];
        }
    }

    /// <summary>Who may read an item at the source; none until <see cref="Permit"/> says.</summary>
    public IReadOnlyList<string> PermissionsOf(string id)
    {
        lock (_gate)
        {
            return _permissions.TryGetValue(id, out var principals) ? principals : [];
        }
    }

    public void Delete(string id)
    {
        lock (_gate)
        {
            var item = _items[id];
            _items[id] = (item.Content, item.Version, ++_sequence, true);
        }
    }

    /// <summary>A code the consent page gave for the challenge of a proof key, which an exchange must show the key of.</summary>
    public string Consent(string challenge)
    {
        var code = $"code-{IdFactory.System.NewGuid():N}";
        _codes[code] = challenge;
        return code;
    }

    /// <summary>The items changed after the sequence given, oldest first.</summary>
    public IReadOnlyList<(string Id, int Version, long Sequence, bool Deleted)> ChangesAfter(long sequence)
    {
        lock (_gate)
        {
            return [.. _items.Where(item => item.Value.Sequence > sequence).OrderBy(item => item.Value.Sequence).Select(item => (item.Key, item.Value.Version, item.Value.Sequence, item.Value.Deleted))];
        }
    }

    /// <summary>Every item the source holds.</summary>
    public IReadOnlyList<(string Id, int Version)> Snapshot()
    {
        lock (_gate)
        {
            return [.. _items.Where(item => !item.Value.Deleted).Select(item => (item.Key, item.Value.Version))];
        }
    }

    public string Fetch(string id)
    {
        Interlocked.Increment(ref _fetches);
        if (FailFetchOf.Contains(id))
        {
            throw new PermanentPortException($"The source cannot give the item {id}.");
        }

        lock (_gate)
        {
            return _items.TryGetValue(id, out var item) && !item.Deleted ? item.Content : throw new PermanentPortException($"The item {id} is not at the source.");
        }
    }

    /// <summary>Fails once before the batch of the number given, when the source was told to.</summary>
    public void CheckBatch(int number)
    {
        if (FailBeforeBatch == number)
        {
            FailBeforeBatch = null;
            throw new PermanentPortException($"The connection dropped before batch {number}.");
        }
    }

    /// <summary>Asks the call to wait, once, when the source was told to; refuses a token it does not accept.</summary>
    public void Check(string? token)
    {
        if (ThrottleNext is { } wait)
        {
            ThrottleNext = null;
            throw new ThrottledPortException("The source asks to wait.", wait);
        }

        if (AcceptedToken is { } accepted && !string.Equals(accepted, token, StringComparison.Ordinal))
        {
            throw new AuthenticationPortException("The source refused the token.");
        }
    }

    /// <summary>Exchanges a code for a token, once, when the proof key matches the challenge it was given for.</summary>
    public string Exchange(string code, string? verifier)
    {
        if (!_codes.TryRemove(code, out var challenge) || verifier is null
            || !string.Equals(challenge, Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_'), StringComparison.Ordinal))
        {
            throw new AuthenticationPortException("The code or its proof key is not valid.");
        }

        Interlocked.Increment(ref _exchanges);
        return Token();
    }

    /// <summary>Gives a new token for a renewal, unless the grant was revoked.</summary>
    public string Refresh()
    {
        if (Revoked)
        {
            throw new AuthenticationPortException("The grant was revoked.");
        }

        Interlocked.Increment(ref _refreshes);
        return Token();
    }

    // A source that checks tokens accepts the one it gave last; one that does not keeps accepting any.
    private string Token()
    {
        var token = $"token-{IdFactory.System.NewGuid():N}";
        if (AcceptedToken is not null)
        {
            AcceptedToken = token;
        }

        return token;
    }
}

/// <summary>
/// The connector of a <see cref="FakeSourceProtocol"/>: a cursor that is the sequence of the last change, batches of the
/// source's batch size, deletions reported, and sign-in with a key or OAuth (the token is read from the secret store
/// the platform keeps it in, as a real connector's is). The settings' <c>prefix</c>, or the link scope's, keeps the items
/// whose id starts with it; <c>incremental</c> false lists every item on each sync, as a source without a cursor does.
/// </summary>
public sealed class FakeConnector(FakeSourceProtocol source, ISecretStore? secrets = null) : IDataSourceConnector, IOAuthConnector
{
    /// <summary>The connector's id.</summary>
    public const string Id = "fake";

    public ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "Fake source",
        AuthMethods = [ConnectorAuthMethod.None, ConnectorAuthMethod.ApiKey, ConnectorAuthMethod.OAuth],
        Capabilities = ConnectorCapabilities.IncrementalCursor | ConnectorCapabilities.DeletionDetection | ConnectorCapabilities.Permissions,
        ConfigSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"clientId":{"type":"string"},"folder":{"type":"string","maxLength":200},"prefix":{"type":"string"},"incremental":{"type":"boolean"},"scope":{"type":"object"}}}"""),
    };

    public OAuthDescriptor OAuth { get; } = new(new Uri("https://auth.fake.example/authorize"), new Uri("https://auth.fake.example/token"), ["read"]);

    public async Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        source.Check(await TokenAsync(config, cancellationToken).ConfigureAwait(false));
        return ValidationOutcome.Valid;
    }

    public async IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        source.Check(await TokenAsync(request.Config, cancellationToken).ConfigureAwait(false));
        var settings = request.Config.Settings;
        var incremental = !(settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("incremental", out var given) && given.ValueKind == JsonValueKind.False);
        var after = incremental && long.TryParse(request.Checkpoint, NumberStyles.None, CultureInfo.InvariantCulture, out var sequence) ? sequence : 0;
        var prefix = PrefixOf(settings);
        var number = 0;
        foreach (var batch in source.ChangesAfter(after).Where(change => change.Id.StartsWith(prefix, StringComparison.Ordinal) && (incremental || !change.Deleted)).Chunk(Math.Max(1, source.BatchSize)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            source.CheckBatch(++number);
            yield return new SourceBatch(
                [.. batch.Select(change => new SourceItem(new SourceItemRef(change.Id, change.Version.ToString(CultureInfo.InvariantCulture)), $"{change.Id}.txt")
                {
                    MediaType = "text/plain",
                    Url = new Uri($"https://fake.example/items/{Uri.EscapeDataString(change.Id)}"),
                    Path = "/items",
                    IsDeleted = change.Deleted,
                    Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["author"] = "fake" },
                    AllowedPrincipals = source.PermissionsOf(change.Id),
                })],
                batch[^1].Sequence.ToString(CultureInfo.InvariantCulture));
        }
    }

    public async IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        source.Check(await TokenAsync(request.Config, cancellationToken).ConfigureAwait(false));
        var prefix = PrefixOf(request.Config.Settings);
        var failAfter = source.FailEnumerationAfter;
        source.FailEnumerationAfter = null;
        var listed = 0;
        foreach (var (id, version) in source.Snapshot().Where(item => item.Id.StartsWith(prefix, StringComparison.Ordinal)))
        {
            if (listed++ == failAfter)
            {
                throw new TransientPortException("The listing was cut off.");
            }

            yield return new SourceItemRef(id, version.ToString(CultureInfo.InvariantCulture));
        }
    }

    public async Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(item);
        source.Check(await TokenAsync(config, cancellationToken).ConfigureAwait(false));
        return new MemoryStream(Encoding.UTF8.GetBytes(source.Fetch(item.ExternalId)));
    }

    public Task<ConnectorCredential> ExchangeAsync(OAuthCallback callback, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return Task.FromResult(Credential(source.Exchange(callback.Code, callback.CodeVerifier)));
    }

    public Task<ConnectorCredential> RefreshAsync(ConnectorCredential credential, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credential);
        return Task.FromResult(Credential(source.Refresh()));
    }

    // The link scope's prefix, or the source's, or every item.
    private static string PrefixOf(JsonElement settings)
    {
        if (settings.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        if (settings.TryGetProperty("scope", out var scope) && scope.ValueKind == JsonValueKind.Object && scope.TryGetProperty("prefix", out var scoped) && scoped.GetString() is { } fromScope)
        {
            return fromScope;
        }

        return settings.TryGetProperty("prefix", out var prefix) && prefix.GetString() is { } given ? given : string.Empty;
    }

    // The token material is the secret's value; the platform keeps it and hands back its reference.
    private ConnectorCredential Credential(string token) =>
        new(ConnectorAuthMethod.OAuth, new SecretRef(JsonSerializer.Serialize(new { access_token = token }))) { ExpiresAt = source.Clock.GetUtcNow() + source.TokenLifetime, Account = "fake-user" };

    private async Task<string?> TokenAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        if (config.Credential is not { } credential)
        {
            return null;
        }

        var value = secrets is null ? credential.Secret.Value : await secrets.RevealAsync(credential.Secret, cancellationToken).ConfigureAwait(false);
        if (credential.Method != ConnectorAuthMethod.OAuth)
        {
            return value;
        }

        using var document = JsonDocument.Parse(value);
        return document.RootElement.GetProperty("access_token").GetString();
    }
}
