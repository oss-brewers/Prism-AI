using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Connectors.Productivity.Tests;

/// <summary>What the connectors share (WP-8.3): their settings, credentials, validation, dates, names and batches.</summary>
[Trait("Category", "Unit")]
public sealed class ConnectorSupportTests
{
    private static ConnectorSettings Settings(string json) => new(JsonDocument.Parse(json).RootElement.Clone());

    [Fact]
    public void Settings__are_read_as_text__flags__numbers__addresses__and_the_link_s_scope()
    {
        var settings = Settings("""{"name":"  docs ","blank":"","on":true,"count":7,"big":1e40,"url":"https://a.example/x","ftp":"ftp://a.example","nothing":null,"scope":{"path":" /team ","other":3}}""");

        (settings.Text("name"), settings.Text("blank"), settings.Text("on"), settings.Text("missing")).Should().Be(("docs", (string?)null, (string?)null, (string?)null));
        (settings.Flag("on", fallback: false), settings.Flag("count", fallback: true)).Should().Be((true, true));
        (settings.Number("count", 1), settings.Number("big", 1), settings.Number("name", 2)).Should().Be((7, 1, 2));
        (settings.Address("url")?.Host, settings.Address("ftp"), settings.Address("name")).Should().Be(("a.example", (Uri?)null, (Uri?)null));
        (settings.Scoped("path"), settings.Scoped("other"), settings.Scoped("absent")).Should().Be(("/team", (string?)null, (string?)null));
        settings.Element("nothing").Should().BeNull();
        Settings("[]").Text("name").Should().BeNull();
        Settings("""{"scope":"all"}""").Scoped("path").Should().BeNull();
    }

    [Fact]
    public async Task A_credential__is_revealed_only_when_there_is_one__and_a_basic_one_is_read_from_its_json()
    {
        var store = new InMemorySecretStore();
        var cancellation = TestContext.Current.CancellationToken;
        var reference = await store.StoreAsync(Abstractions.Security.SecretScope.Platform, "c", "value", cancellation);
        var settings = JsonDocument.Parse("{}").RootElement.Clone();

        (await ConnectorSupport.SecretAsync(new ConnectorConfig(settings) { Credential = new ConnectorCredential(ConnectorAuthMethod.ApiKey, reference) }, store, cancellation)).Should().Be("value");
        (await ConnectorSupport.SecretAsync(new ConnectorConfig(settings), store, cancellation)).Should().BeNull();
        ConnectorSupport.Basic("""{"username":"dana","password":"pw"}""").Should().Be(("dana", "pw"));
        ConnectorSupport.Basic("""{"username":"dana"}""").Should().BeNull();
        ConnectorSupport.Basic("not json").Should().BeNull();
        ConnectorSupport.Basic(null).Should().BeNull();
        ConnectorSupport.BasicHeader("a", "b").Should().Be("Basic YTpi");
    }

    [Fact]
    public async Task Validation__reports_the_settings_first__then_what_the_call_refused()
    {
        var cancellation = TestContext.Current.CancellationToken;

        (await ConnectorSupport.ValidateAsync([new ValidationIssue("url", "Give an address.")], () => Task.CompletedTask, cancellation)).Issues.Should().ContainSingle().Which.Field.Should().Be("url");
        (await ConnectorSupport.ValidateAsync([], () => Task.CompletedTask, cancellation)).IsValid.Should().BeTrue();
        (await ConnectorSupport.ValidateAsync([], () => throw new AuthenticationPortException("No."), cancellation)).Issues.Single().Field.Should().Be("credential");
        (await ConnectorSupport.ValidateAsync([], () => throw new PermanentPortException("Gone."), cancellation)).Issues.Single().Message.Should().Be("Gone.");
        ConnectorSupport.Outcome([]).IsValid.Should().BeTrue();
    }

    [Fact]
    public void Dates_and_names__are_read_as_the_sources_write_them()
    {
        ConnectorSupport.Date("2026-12-04T10:00:00Z").Should().Be(new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero));
        ConnectorSupport.Date("Fri, 04 Dec 2026 10:00:00 GMT").Should().Be(new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero));
        (ConnectorSupport.Date("soon"), ConnectorSupport.Date(""), ConnectorSupport.Date(null)).Should().Be(((DateTimeOffset?)null, (DateTimeOffset?)null, (DateTimeOffset?)null));
        (ConnectorSupport.NameOf("a/b/c.txt"), ConnectorSupport.NameOf("folder/"), ConnectorSupport.NameOf("plain")).Should().Be(("c.txt", "folder", "plain"));
    }

    [Fact]
    public async Task A_listing__is_batched_after_its_checkpoint__the_last_batch_without_one()
    {
        static async IAsyncEnumerable<SourceItem> Listing()
        {
            foreach (var id in new[] { "a", "b", "c" })
            {
                await Task.Yield();
                yield return new SourceItem(new SourceItemRef(id, "1"), id);
            }
        }

        var batches = new List<SourceBatch>();
        await foreach (var batch in ConnectorSupport.BatchesAsync(Listing(), "a", TestContext.Current.CancellationToken))
        {
            batches.Add(batch);
        }

        batches.Should().ContainSingle();
        batches[0].Items.Select(item => item.Reference.ExternalId).Should().Equal("b", "c");
        batches[0].Checkpoint.Should().BeNull();
    }
}
