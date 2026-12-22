using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Conformance;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Plugins.Connectors.Web.Tests;

public sealed class SitemapFixture() : WebFixture("""{"url":"https://site.example/"}""")
{
    public override IDataSourceConnector Connector => new SitemapConnector(Web.Clients(), TimeProvider.System);

    public override string ExternalIdOf(string id) => $"https://site.example/pages/{Uri.EscapeDataString(id)}";
}

public sealed class RssFixture() : WebFixture("""{"url":"https://site.example/feed.xml","fetchArticles":true}""")
{
    public override IDataSourceConnector Connector => new RssConnector(Web.Clients(), TimeProvider.System);
}

public sealed class RestFixture() : WebFixture(
    """{"listUrl":"https://site.example/api/items","itemsPath":"data.items","idField":"attributes.id","updatedField":"attributes.updated_at","titleField":"attributes.title","contentField":"attributes.body","pagination":{"style":"page","pageSize":2}}""",
    ConnectorAuthMethod.ApiKey,
    "api-token-1")
{
    private RestApiConnector? _connector;

    // One connector, which keeps the content of its latest listing for its fetches.
    public override IDataSourceConnector Connector => _connector ??= new RestApiConnector(Web.Clients(), Secrets, TimeProvider.System);
}

[Trait("Category", "Conformance")]
public sealed class SitemapConformance(SitemapFixture fixture) : ConnectorConformanceTests<SitemapFixture>(fixture), IClassFixture<SitemapFixture>;

[Trait("Category", "Conformance")]
public sealed class RssConformance(RssFixture fixture) : ConnectorConformanceTests<RssFixture>(fixture), IClassFixture<RssFixture>;

[Trait("Category", "Conformance")]
public sealed class RestApiConformance(RestFixture fixture) : ConnectorConformanceTests<RestFixture>(fixture), IClassFixture<RestFixture>;

/// <summary>The sitemap connector (WP-8.3): nested indexes, robots rules, other hosts, unchanged pages and pages without a date.</summary>
[Trait("Category", "Unit")]
public sealed class SitemapConnectorTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static async Task<List<SourceItem>> SyncAsync(IDataSourceConnector connector, ConnectorConfig config)
    {
        var items = new List<SourceItem>();
        await foreach (var batch in connector.SyncAsync(new SyncRequest(config), Cancellation))
        {
            items.AddRange(batch.Items);
        }

        return items;
    }

    [Fact]
    public async Task Nested_sitemap_indexes__are_followed_on_the_site_s_own_host__and_robots_disallow_is_respected()
    {
        var fixture = new SitemapFixture();
        foreach (var id in new[] { "a", "b", "c" })
        {
            fixture.Web.Put(id, $"<p>{id}</p>");
        }

        var pages = await SyncAsync(fixture.Connector, fixture.Config);

        pages.Select(page => page.Reference.ExternalId).Should().Equal("https://site.example/pages/a", "https://site.example/pages/b", "https://site.example/pages/c");
        pages.Should().OnlyContain(page => page.MediaType == "text/html" && page.Reference.ModifiedAt != null);
        fixture.Web.Requests.Should().NotContain(request => request.RequestUri!.Host == "elsewhere.example", "a sitemap on another host is not followed");
        fixture.Web.Requests.Should().NotContain(request => request.RequestUri!.AbsolutePath.StartsWith("/pages/", StringComparison.Ordinal), "a dated page is not fetched to be listed");
    }

    [Fact]
    public async Task An_unchanged_lastmod__is_the_same_version__and_a_page_without_one_is_known_by_its_hash()
    {
        var fixture = new SitemapFixture();
        fixture.Web.Put("a", "<p>a</p>");
        var first = await SyncAsync(fixture.Connector, fixture.Config);
        var again = await SyncAsync(fixture.Connector, fixture.Config);
        fixture.Web.LastModified = false;
        var hashed = await SyncAsync(fixture.Connector, fixture.Config);
        fixture.Web.Put("a", "<p>a, changed</p>");
        var rehashed = await SyncAsync(fixture.Connector, fixture.Config);

        again[0].Reference.Version.Should().Be(first[0].Reference.Version);
        hashed[0].Reference.Version.Should().StartWith("sha256:");
        rehashed[0].Reference.Version.Should().NotBe(hashed[0].Reference.Version);
    }

    [Fact]
    public async Task A_site_without_robots_rules__is_read_from_its_sitemap_xml__and_a_scope_narrows_the_pages()
    {
        var fixture = new SitemapFixture();
        fixture.Web.Robots = null;
        fixture.Web.Put("a", "a");
        var direct = new SitemapConnector(fixture.Web.Clients(), TimeProvider.System);

        var none = async () => await SyncAsync(direct, fixture.Config);
        var fromSitemap = await SyncAsync(direct, new ConnectorConfig(JsonSerializer.SerializeToElement(new { url = "https://site.example/sitemap-1.xml", scope = new { prefix = "/pages/" } })));
        var narrowed = await SyncAsync(direct, new ConnectorConfig(JsonSerializer.SerializeToElement(new { url = "https://site.example/sitemap-1.xml", scope = new { prefix = "/other/" } })));

        (await none.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain("https://site.example/sitemap.xml could not be read");
        fixture.Web.Requests.Should().Contain(request => request.RequestUri!.AbsolutePath == "/sitemap.xml");
        fromSitemap.Select(page => page.Reference.ExternalId).Should().Equal("https://site.example/pages/a");
        narrowed.Should().BeEmpty();
    }

    [Theory]
    [InlineData("/private/page", false)]
    [InlineData("/private/open/page", true)]
    [InlineData("/public", true)]
    [InlineData("/search?q=1", false)]
    [InlineData("/file.pdf", false)]
    [InlineData("/file.pdf.html", true)]
    public void Robots_rules__the_longest_match_decides__for_this_agent_before_any(string path, bool allowed)
    {
        var rules = SitemapConnector.Robots("""
            User-agent: other
            Disallow: /

            User-agent: PrismRag
            User-agent: *
            Disallow: /private/
            Allow: /private/open/
            Disallow: /search
            Disallow: /*.pdf$
            """);

        rules(path).Should().Be(allowed);
    }

    [Fact]
    public void Robots_rules_for_every_agent__apply_when_none_names_this_one__and_name_the_sitemaps()
    {
        var rules = SitemapConnector.Robots("User-agent: *\nDisallow: /a\n# a comment\n");
        var sitemaps = SitemapConnector.SitemapsOf("Sitemap: https://site.example/one.xml\nsitemap: /two.xml\n", new Uri("https://site.example/"));

        (rules("/a/b"), rules("/b")).Should().Be((false, true));
        SitemapConnector.Robots(string.Empty)("/anything").Should().BeTrue();
        sitemaps.Select(sitemap => sitemap.AbsoluteUri).Should().Equal("https://site.example/one.xml", "https://site.example/two.xml");
    }
}

/// <summary>The feed connector (WP-8.3): RSS 2.0 and Atom, an item's own content or its article, and an item without a date.</summary>
[Trait("Category", "Unit")]
public sealed class RssConnectorTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_item__becomes_an_html_document_of_its_title_and_content__unless_its_article_is_read()
    {
        var fixture = new RssFixture();
        fixture.Web.Put("first", "Some <b>bold</b> news");
        var config = new ConnectorConfig(JsonSerializer.SerializeToElement(new { url = "https://site.example/feed.xml" }));
        var items = new List<SourceItem>();
        await foreach (var batch in fixture.Connector.SyncAsync(new SyncRequest(config), Cancellation))
        {
            items.AddRange(batch.Items);
        }

        await using var content = await fixture.Connector.FetchAsync(config, items[0].Reference, Cancellation);
        var html = await new StreamReader(content).ReadToEndAsync(Cancellation);

        (items[0].Reference.ExternalId, items[0].Name, items[0].Url!.AbsoluteUri).Should().Be(("first", "Title of first.html", "https://site.example/articles/first"));
        html.Should().Contain("<h1>Title of first</h1>").And.Contain("<p>Some <b>bold</b> news</p>");
        var gone = async () => await fixture.Connector.FetchAsync(config, new SourceItemRef("missing"), Cancellation);
        await gone.Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public void An_atom_feed__and_items_without_a_guid_or_a_date__are_read()
    {
        var atom = RssConnector.Parse("""
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry><id>urn:1</id><title>One</title><link rel="alternate" href="https://site.example/1"/><updated>2026-12-01T00:00:00Z</updated><content>Body</content></entry>
              <entry><title>No id</title><link href="https://site.example/2"/><summary>Summary</summary></entry>
              <entry><title>Nothing</title></entry>
            </feed>
            """);
        var rss = RssConnector.Parse("""<rss><channel><item><link>https://site.example/x</link><title>X</title></item><item><title>No link</title></item></channel></rss>""");

        atom.Select(item => (item.Id, item.Html, item.Date)).Should().Equal(("urn:1", "Body", "2026-12-01T00:00:00Z"), ("https://site.example/2", "Summary", null));
        rss.Should().ContainSingle().Which.Id.Should().Be("https://site.example/x");
    }

    [Fact]
    public void A_link_that_is_not_an_http_address__is_no_link__whatever_the_platform_parses_it_as()
    {
        // On Unix a relative link parses as an absolute file URI; a file link is no web address either.
        var rss = RssConnector.Parse("""
            <rss><channel>
              <item><guid>1</guid><link>/posts/1</link><title>Relative</title></item>
              <item><guid>2</guid><link>file:///etc/hosts</link><title>File</title></item>
              <item><guid>3</guid><link>https://site.example/3</link><title>Web</title></item>
            </channel></rss>
            """);

        rss.Select(item => item.Link).Should().Equal(null, null, new Uri("https://site.example/3"));
    }

    [Fact]
    public async Task Items_without_dates__are_versioned_by_their_content()
    {
        var fixture = new RssFixture();
        fixture.Web.Atom = true;
        fixture.Web.Put("a", "one");
        var versions = new List<string?>();
        await foreach (var batch in fixture.Connector.SyncAsync(new SyncRequest(fixture.Config), Cancellation))
        {
            versions.AddRange(batch.Items.Select(item => item.Reference.Version));
        }

        versions.Should().ContainSingle().Which.Should().NotBeNullOrEmpty();
    }
}

/// <summary>The REST connector (WP-8.3): each paging style, nested fields, a detail endpoint, keys and the mapping's faults.</summary>
[Trait("Category", "Unit")]
public sealed class RestApiConnectorTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static async Task<List<SourceItem>> SyncAsync(IDataSourceConnector connector, ConnectorConfig config)
    {
        var items = new List<SourceItem>();
        await foreach (var batch in connector.SyncAsync(new SyncRequest(config), Cancellation))
        {
            items.AddRange(batch.Items);
        }

        return items;
    }

    private static ConnectorConfig Config(RestFixture fixture, object pagination, string? detailUrl = null, string? apiKeyHeader = null) =>
        fixture.Config with
        {
            Settings = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["listUrl"] = "https://site.example/api/items",
                ["itemsPath"] = "data.items",
                ["idField"] = "attributes.id",
                ["updatedField"] = "attributes.updated_at",
                ["titleField"] = "attributes.title",
                ["contentField"] = detailUrl is null ? "attributes.body" : null,
                ["detailUrl"] = detailUrl,
                ["apiKeyHeader"] = apiKeyHeader,
                ["pagination"] = pagination,
            }.Where(entry => entry.Value is not null).ToDictionary()),
        };

    [Theory]
    [InlineData("page")]
    [InlineData("offset")]
    [InlineData("cursor")]
    [InlineData("link")]
    public async Task Every_paging_style__reads_every_page(string style)
    {
        var fixture = new RestFixture();
        fixture.Web.Paging = style;
        foreach (var id in new[] { "a", "b", "c", "d", "e" })
        {
            fixture.Web.Put(id, $"content of {id}");
        }

        var items = await SyncAsync(fixture.Connector, Config(fixture, new { style, pageSize = 2, nextLinkField = "links.next" }));

        items.Select(item => item.Reference.ExternalId).Should().Equal("a", "b", "c", "d", "e");
        items[0].Name.Should().Be("Title of a");
        items[0].Metadata["source_id"].Should().Be("a");
    }

    [Fact]
    public async Task A_detail_endpoint__gives_the_content__and_a_key_goes_in_the_header_named()
    {
        var fixture = new RestFixture();
        fixture.Web.Put("a", "content of a");
        var config = Config(fixture, new { style = "none" }, "https://site.example/api/items/{id}", "X-Api-Key");

        var items = await SyncAsync(fixture.Connector, config);
        await using var content = await fixture.Connector.FetchAsync(config, items[0].Reference, Cancellation);

        (await new StreamReader(content).ReadToEndAsync(Cancellation)).Should().Be("content of a");
        fixture.Web.Requests.Should().OnlyContain(request => request.Headers.GetValues("X-Api-Key").Single() == "api-token-1");
    }

    [Fact]
    public async Task The_default_key__is_a_bearer_token__and_an_item_without_a_time_is_known_by_its_hash()
    {
        var fixture = new RestFixture();
        fixture.Web.Put("a", "content of a");
        var settings = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(fixture.Config.Settings.GetRawText())!;
        settings.Remove("updatedField");

        var items = await SyncAsync(fixture.Connector, fixture.Config with { Settings = JsonSerializer.SerializeToElement(settings) });

        fixture.Web.Requests[0].Headers.Authorization!.ToString().Should().Be("Bearer api-token-1");
        items[0].Reference.Version.Should().StartWith("sha256:");
    }

    [Fact]
    public async Task A_mapping_at_fault__is_named_before_any_call__and_an_answer_without_items_fails()
    {
        var fixture = new RestFixture();
        var invalid = await fixture.Connector.ValidateAsync(new ConnectorConfig(JsonSerializer.SerializeToElement(new { listUrl = "nowhere", detailUrl = "https://x.example/" })), Cancellation);
        var wrongPath = fixture.Config with { Settings = JsonSerializer.SerializeToElement(new { listUrl = "https://site.example/api/items", idField = "id", contentField = "body", itemsPath = "missing" }) };

        invalid.Issues.Select(issue => issue.Field).Should().BeEquivalentTo("listUrl", "idField", "detailUrl");
        var syncing = async () => await SyncAsync(fixture.Connector, wrongPath);
        (await syncing.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain("missing");
    }

    [Fact]
    public void A_dotted_path__reads_objects_and_arrays()
    {
        var value = JsonDocument.Parse("""{"a":{"b":[{"c":1},{"c":"two"}]},"n":null}""").RootElement;

        RestApiConnector.At(value, "a.b.1.c")!.Value.GetString().Should().Be("two");
        RestApiConnector.At(value, "a.b.5").Should().BeNull();
        RestApiConnector.At(value, "n").Should().BeNull();
        RestApiConnector.At(value, null)!.Value.ValueKind.Should().Be(JsonValueKind.Object);
    }
}

/// <summary>The web connectors refuse a private address, and name their plugins.</summary>
[Trait("Category", "Unit")]
public sealed class WebConnectorGuardTests
{
    [Fact]
    public async Task A_private_address__is_refused_by_the_ssrf_guard()
    {
        var services = new ServiceCollection().AddGuardedHttp(new ConfigurationBuilder().Build()).BuildServiceProvider();
        await using (services)
        {
            var clients = services.GetRequiredService<IGuardedHttpClientFactory>();
            var cases = new (IDataSourceConnector Connector, object Settings)[]
            {
                (new SitemapConnector(clients, TimeProvider.System), new { url = "http://127.0.0.1:9/sitemap.xml" }),
                (new RssConnector(clients, TimeProvider.System), new { url = "http://10.0.0.1/feed.xml" }),
                (new RestApiConnector(clients, new Testing.Plugins.InMemorySecretStore(), TimeProvider.System), new { listUrl = "http://169.254.169.254/latest", idField = "id", contentField = "c" }),
            };

            foreach (var (connector, settings) in cases)
            {
                var syncing = async () =>
                {
                    await foreach (var _ in connector.SyncAsync(new SyncRequest(new ConnectorConfig(JsonSerializer.SerializeToElement(settings))), TestContext.Current.CancellationToken))
                    {
                    }
                };
                await syncing.Should().ThrowAsync<PortException>();
            }
        }
    }

    [Fact]
    public void The_plugins__register_their_connectors_under_their_ids()
    {
        new[] { SitemapPlugin.PluginId, RssPlugin.PluginId, RestApiPlugin.PluginId }.Should().Equal("connector.sitemap", "connector.rss", "connector.rest");
        new IDataSourceConnector[] { new SitemapFixture().Connector, new RssFixture().Connector, new RestFixture().Connector }
            .Select(connector => connector.Descriptor.Id).Should().Equal(SitemapConnector.Id, RssConnector.Id, RestApiConnector.Id);
    }
}

/// <summary>
/// The web connectors against the SSRF set (WP-8.11, NFR-SEC-010): a sitemap, a feed or a REST listing at a loopback,
/// private, link-local or encoded address is refused by the guarded client before anything is fetched.
/// </summary>
[Trait("Category", "Security")]
public sealed class SsrfConnectorSetTests
{
    public static TheoryData<string> Forbidden =>
    [
        "http://127.0.0.1/", "http://localhost/", "http://[::1]/", "http://10.0.0.5/", "http://192.168.1.1/", "http://172.16.0.1/",
        "http://169.254.169.254/latest/meta-data/", "http://2130706433/", "http://0x7f.0.0.1/", "http://127.1/", "http://[::ffff:127.0.0.1]/",
    ];

    [Theory]
    [MemberData(nameof(Forbidden))]
    public async Task Every_web_connector__refuses_a_private_address(string address)
    {
        var services = new ServiceCollection().AddGuardedHttp(new ConfigurationBuilder().Build()).BuildServiceProvider();
        await using (services)
        {
            var clients = services.GetRequiredService<IGuardedHttpClientFactory>();
            var cases = new (IDataSourceConnector Connector, object Settings)[]
            {
                (new SitemapConnector(clients, TimeProvider.System), new { url = address + "sitemap.xml" }),
                (new RssConnector(clients, TimeProvider.System), new { url = address + "feed.xml" }),
                (new RestApiConnector(clients, new Testing.Plugins.InMemorySecretStore(), TimeProvider.System), new { listUrl = address + "items", idField = "id", contentField = "c" }),
            };

            foreach (var (connector, settings) in cases)
            {
                var syncing = async () =>
                {
                    await foreach (var _ in connector.SyncAsync(new SyncRequest(new ConnectorConfig(JsonSerializer.SerializeToElement(settings))), TestContext.Current.CancellationToken))
                    {
                    }
                };

                await syncing.Should().ThrowAsync<PortException>($"{connector.Descriptor.Id} must not reach {address}");
            }
        }
    }
}
