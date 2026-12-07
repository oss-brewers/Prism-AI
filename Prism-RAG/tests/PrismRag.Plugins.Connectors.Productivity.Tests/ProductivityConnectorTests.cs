using System.Security.Cryptography;
using System.Text.Json;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.Conformance;

namespace PrismRag.Plugins.Connectors.Productivity.Tests;

public sealed class OneDriveFixture() : ProductivityFixture("graph",
    """{"clientId":"client-1","graphEndpoint":"https://graph.example/v1.0/","loginEndpoint":"https://login.example/"}""",
    ConnectorAuthMethod.OAuth, Material(new Uri("https://login.example/organizations/oauth2/v2.0/token")))
{
    private OneDriveConnector? _connector;

    public override IDataSourceConnector Connector => _connector ??= new OneDriveConnector(Api.Clients(), Secrets, TimeProvider.System);

    public override ConnectorCredential? RenewableCredential => Credential;
}

public sealed class GoogleDriveFixture() : ProductivityFixture("drive",
    """{"clientId":"client-1","apiEndpoint":"https://drive.example/drive/v3/","tokenEndpoint":"https://oauth.example/token"}""",
    ConnectorAuthMethod.OAuth, Material(new Uri("https://oauth.example/token")))
{
    private GoogleDriveConnector? _connector;

    public override IDataSourceConnector Connector => _connector ??= new GoogleDriveConnector(Api.Clients(), Secrets, TimeProvider.System);

    public override ConnectorCredential? RenewableCredential => Credential;
}

public sealed class ConfluenceFixture() : ProductivityFixture("confluence",
    """{"baseUrl":"https://wiki.example/wiki"}""",
    ConnectorAuthMethod.Basic, JsonSerializer.Serialize(new { username = "dana@example.com", password = "api-" + "token-value" }))
{
    public override IDataSourceConnector Connector => new ConfluenceConnector(Api.Clients(), Secrets, TimeProvider.System);
}

public sealed class NotionFixture() : ProductivityFixture("notion",
    """{"apiEndpoint":"https://notion.example/v1/"}""",
    ConnectorAuthMethod.ApiKey, "integration-token")
{
    public override IDataSourceConnector Connector => new NotionConnector(Api.Clients(), Secrets, TimeProvider.System);
}

public sealed class GitHubFixture() : ProductivityFixture("github",
    """{"owner":"octo","repository":"docs","issues":false,"apiEndpoint":"https://gh.example/"}""",
    ConnectorAuthMethod.ApiKey, "github-token")
{
    private GitHubConnector? _connector;

    // One connector, which keeps an app installation's token between calls.
    public override IDataSourceConnector Connector => _connector ??= new GitHubConnector(Api.Clients(), Secrets, TimeProvider.System);

    public override string ExternalIdOf(string id) => $"file/docs/{id}.md";
}

[Trait("Category", "Conformance")]
public sealed class OneDriveConformance(OneDriveFixture fixture) : ConnectorConformanceTests<OneDriveFixture>(fixture), IClassFixture<OneDriveFixture>;

[Trait("Category", "Conformance")]
public sealed class GoogleDriveConformance(GoogleDriveFixture fixture) : ConnectorConformanceTests<GoogleDriveFixture>(fixture), IClassFixture<GoogleDriveFixture>;

[Trait("Category", "Conformance")]
public sealed class ConfluenceConformance(ConfluenceFixture fixture) : ConnectorConformanceTests<ConfluenceFixture>(fixture), IClassFixture<ConfluenceFixture>;

[Trait("Category", "Conformance")]
public sealed class NotionConformance(NotionFixture fixture) : ConnectorConformanceTests<NotionFixture>(fixture), IClassFixture<NotionFixture>;

[Trait("Category", "Conformance")]
public sealed class GitHubConformance(GitHubFixture fixture) : ConnectorConformanceTests<GitHubFixture>(fixture), IClassFixture<GitHubFixture>;

internal static class Sync
{
    public static async Task<List<SourceItem>> AllAsync(IDataSourceConnector connector, ConnectorConfig config, string? checkpoint = null)
    {
        var items = new List<SourceItem>();
        await foreach (var batch in connector.SyncAsync(new SyncRequest(config) { Checkpoint = checkpoint }, TestContext.Current.CancellationToken))
        {
            items.AddRange(batch.Items);
        }

        return items;
    }

    public static async Task<string> TextAsync(Stream content)
    {
        await using (content)
        {
            return await new StreamReader(content).ReadToEndAsync(TestContext.Current.CancellationToken);
        }
    }

    public static ConnectorConfig With(ConnectorConfig config, object settings) => config with { Settings = JsonSerializer.SerializeToElement(settings) };

    public static async Task<ConnectorConfig> SignedInAsync(ProductivityFixture fixture, ConnectorAuthMethod method, string secret, object settings) =>
        new(JsonSerializer.SerializeToElement(settings))
        {
            Credential = new ConnectorCredential(method, await fixture.Secrets.StoreAsync(SecretScope.Platform, SharedKernel.Ids.IdFactory.System.NewGuid().ToString("N"), secret, TestContext.Current.CancellationToken)),
        };
}

/// <summary>Microsoft Graph's drives (WP-8.4): a drive item mapped, a SharePoint library found, the delta's deletions, an app's credentials and the OAuth exchange.</summary>
[Trait("Category", "Unit")]
public sealed class GraphDriveMappingTests
{
    [Fact]
    public async Task A_drive_item__becomes_a_source_item_with_its_address_author_times_and_path__and_a_folder_does_not()
    {
        var fixture = new OneDriveFixture();
        fixture.Api.Put("report", "content of report", "application/pdf");

        var items = await Sync.AllAsync(fixture.Connector, fixture.Config);

        var item = items.Should().ContainSingle().Subject;
        (item.Reference.ExternalId, item.Name, item.MediaType, item.Path, item.Reference.Version).Should().Be(("report", "report.txt", "application/pdf", "/Shared Docs", "c-1"));
        (item.Url!.AbsoluteUri, item.Metadata["author"], item.Reference.ModifiedAt).Should().Be(("https://contoso.example/report", "Dana", fixture.Api.Now));
        GraphDriveConnector.Map(JsonDocument.Parse("""{"id":"f","name":"Folder","folder":{}}""").RootElement, null).Should().BeNull();
        GraphDriveConnector.Map(JsonDocument.Parse("""{"id":"x","name":"a.txt","file":{},"parentReference":{"path":"/drive/root:/Other"}}""").RootElement, "/Shared Docs").Should().BeNull("it is out of the folder");
    }

    [Fact]
    public async Task A_sharepoint_library__is_found_by_its_site_and_name__and_a_deletion_comes_through_the_delta()
    {
        var fixture = new OneDriveFixture();
        var sharepoint = new SharePointConnector(fixture.Api.Clients(), fixture.Secrets, TimeProvider.System);
        var config = Sync.With(fixture.Config, new { site = "contoso.sharepoint.com:/sites/Team", graphEndpoint = "https://graph.example/v1.0/" });
        fixture.Api.Put("a", "content of a");
        fixture.Api.Put("b", "content of b");

        var batches = new List<SourceBatch>();
        await foreach (var batch in sharepoint.SyncAsync(new SyncRequest(config), TestContext.Current.CancellationToken))
        {
            batches.Add(batch);
        }

        fixture.Api.Delete("a");
        var later = await Sync.AllAsync(sharepoint, config, batches[^1].Checkpoint);
        var missingLibrary = await sharepoint.ValidateAsync(Sync.With(fixture.Config, new { site = "contoso.sharepoint.com:/sites/Team", library = "Missing", graphEndpoint = "https://graph.example/v1.0/" }), TestContext.Current.CancellationToken);

        fixture.Api.Requests.Should().Contain(request => request.RequestUri!.AbsolutePath == "/v1.0/drives/drive-1/root/delta");
        batches[^1].Checkpoint.Should().Contain("token=");
        later.Should().ContainSingle().Which.Should().Match<SourceItem>(item => item.IsDeleted && item.Reference.ExternalId == "a");
        missingLibrary.Issues.Should().ContainSingle().Which.Message.Should().Contain("Missing");
        (await sharepoint.ValidateAsync(new ConnectorConfig(JsonSerializer.SerializeToElement(new { })), TestContext.Current.CancellationToken)).Issues.Select(issue => issue.Field).Should().Equal("site");
    }

    [Fact]
    public async Task An_application__signs_in_with_its_client_credentials__once__and_must_name_the_drive()
    {
        var fixture = new OneDriveFixture();
        fixture.Api.Put("a", "content of a");
        var credentials = JsonSerializer.Serialize(new { tenantId = "tenant-1", clientId = "app-1", clientSecret = "app-secret-value" });
        var config = await Sync.SignedInAsync(fixture, ConnectorAuthMethod.ServiceAccount, credentials, new { userId = "dana", graphEndpoint = "https://graph.example/v1.0/", loginEndpoint = "https://login.example/" });
        var unnamed = await Sync.SignedInAsync(fixture, ConnectorAuthMethod.ServiceAccount, credentials, new { graphEndpoint = "https://graph.example/v1.0/", loginEndpoint = "https://login.example/" });

        await Sync.AllAsync(fixture.Connector, config);
        await Sync.AllAsync(fixture.Connector, config);
        var outcome = await fixture.Connector.ValidateAsync(unnamed, TestContext.Current.CancellationToken);

        fixture.Api.TokenRequests.Should().ContainSingle().Which.Should().Contain("grant_type=client_credentials").And.Contain("scope=https%3A%2F%2Fgraph.microsoft.com%2F.default");
        fixture.Api.Requests.Should().Contain(request => request.RequestUri!.AbsolutePath == "/v1.0/users/dana/drive/root/delta");
        fixture.Api.Requests.Should().Contain(request => request.RequestUri!.AbsolutePath == "/tenant-1/oauth2/v2.0/token");
        outcome.Issues.Should().ContainSingle().Which.Message.Should().Contain("driveId or userId");
    }

    [Fact]
    public async Task A_code__is_exchanged_with_its_proof_key_for_tokens_kept_with_the_account__and_a_revoked_grant_is_refused()
    {
        var fixture = new OneDriveFixture();
        var connector = (IOAuthConnector)fixture.Connector;

        var credential = await connector.ExchangeAsync(new OAuthCallback("code-1", new Uri("https://prism.example/api/v1/oauth/callback/onedrive")) { CodeVerifier = "verifier-1", Config = fixture.Config }, TestContext.Current.CancellationToken);
        fixture.Api.RefuseGrants = true;
        var refusing = async () => await connector.RefreshAsync(fixture.Credential, TestContext.Current.CancellationToken);

        fixture.Api.TokenRequests[0].Should().Contain("grant_type=authorization_code").And.Contain("code_verifier=verifier-1").And.Contain("client_id=client-1").And.NotContain("client_secret");
        (credential.Method, credential.Account).Should().Be((ConnectorAuthMethod.OAuth, "dana@contoso.example"));
        JsonDocument.Parse(credential.Secret.Value).RootElement.GetProperty("refresh_token").GetString().Should().Be("refresh-1");
        await refusing.Should().ThrowAsync<AuthenticationPortException>();
        connector.OAuth.Scopes.Should().Contain("offline_access");
    }
}

/// <summary>Google Drive (WP-8.4): files mapped, native documents exported, the changes feed with its deletions, a service account and an OAuth client's secret; who may read a file (WP-10.2).</summary>
[Trait("Category", "Unit")]
public sealed class GoogleDriveMappingTests
{
    [Fact]
    public async Task A_google_document__is_exported_as_an_office_file__and_a_form_is_left_out()
    {
        var fixture = new GoogleDriveFixture();
        fixture.Api.Put("plan", "the plan", "application/vnd.google-apps.document");
        fixture.Api.Put("form", "a form", "application/vnd.google-apps.form");
        fixture.Api.Put("notes", "content of notes");

        var items = await Sync.AllAsync(fixture.Connector, fixture.Config);
        var plan = items.Single(item => item.Reference.ExternalId == "plan");
        var exported = await Sync.TextAsync(await fixture.Connector.FetchAsync(fixture.Config, plan.Reference, TestContext.Current.CancellationToken));

        items.Select(item => item.Reference.ExternalId).Should().BeEquivalentTo("plan", "notes");
        (plan.Name, plan.MediaType, plan.Metadata["author"], plan.Url!.AbsoluteUri).Should().Be(("plan.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "Dana", "https://drive.example/file/plan"));
        exported.Should().StartWith("exported as application/vnd.openxmlformats-officedocument.wordprocessingml.document");
    }

    [Fact]
    public async Task A_file__reports_who_may_read_it__as_source_principals()
    {
        var fixture = new GoogleDriveFixture();
        fixture.Api.Put("notes", "content of notes");

        var item = (await Sync.AllAsync(fixture.Connector, fixture.Config)).Single();

        fixture.Connector.Descriptor.Capabilities.Should().HaveFlag(ConnectorCapabilities.Permissions);
        item.AllowedPrincipals.Should().Equal("group:team@example.com", "user:dana@example.com");
    }

    [Theory]
    [InlineData("""{"permissions":[{"type":"anyone","role":"reader"}]}""", new[] { "anyone" })]
    [InlineData("""{"permissions":[{"type":"domain","domain":"Example.ORG","role":"reader"},{"type":"user","emailAddress":"ada@example.org"}]}""", new[] { "domain:example.org", "user:ada@example.org" })]
    [InlineData("""{"permissions":[{"type":"user"},{"type":"group","emailAddress":" "},{"type":"unknown","emailAddress":"x@example.org"}]}""", new string[0])]
    [InlineData("""{"id":"shared-drive-file"}""", new string[0])]
    public void Permissions__map_to_source_principals__and_an_unlisted_or_incomplete_one_to_none(string file, string[] expected) =>
        GoogleDriveConnector.PrincipalsOf(JsonDocument.Parse(file).RootElement).Should().Equal(expected);

    [Fact]
    public async Task The_changes_feed__brings_what_changed_and_what_was_removed__and_a_folder_keeps_its_own_files()
    {
        var fixture = new GoogleDriveFixture();
        fixture.Api.Put("a", "content of a");
        var first = new List<SourceBatch>();
        await foreach (var batch in fixture.Connector.SyncAsync(new SyncRequest(fixture.Config), TestContext.Current.CancellationToken))
        {
            first.Add(batch);
        }

        fixture.Api.Put("b", "content of b");
        fixture.Api.Delete("a");
        var changes = await Sync.AllAsync(fixture.Connector, fixture.Config, first[^1].Checkpoint);
        var inFolder = await Sync.AllAsync(fixture.Connector, Sync.With(fixture.Config, new { apiEndpoint = "https://drive.example/drive/v3/", folderId = "folder-1" }));
        var elsewhere = await Sync.AllAsync(fixture.Connector, Sync.With(fixture.Config, new { apiEndpoint = "https://drive.example/drive/v3/", folderId = "folder-2" }));

        first[^1].Checkpoint.Should().StartWith("changes:");
        changes.Select(item => (item.Reference.ExternalId, item.IsDeleted)).Should().BeEquivalentTo([("b", false), ("a", true)]);
        inFolder.Should().ContainSingle();
        elsewhere.Should().BeEmpty();
    }

    [Fact]
    public async Task A_service_account__signs_an_assertion_for_its_user__and_an_oauth_client_sends_its_secret()
    {
        var fixture = new GoogleDriveFixture();
        using var rsa = RSA.Create(2048);
        var key = JsonSerializer.Serialize(new { client_email = "reader@project.iam.gserviceaccount.com", private_key = rsa.ExportPkcs8PrivateKeyPem() });
        var config = await Sync.SignedInAsync(fixture, ConnectorAuthMethod.ServiceAccount, key, new { apiEndpoint = "https://drive.example/drive/v3/", tokenEndpoint = "https://oauth.example/token", subject = "dana@example.com" });

        var outcome = await fixture.Connector.ValidateAsync(config, TestContext.Current.CancellationToken);
        var credential = await ((IOAuthConnector)fixture.Connector).ExchangeAsync(
            new OAuthCallback("code-2", new Uri("https://prism.example/cb")) { Config = Sync.With(fixture.Config, new { clientId = "client-1", clientSecret = "installed-app-secret", apiEndpoint = "https://drive.example/drive/v3/", tokenEndpoint = "https://oauth.example/token" }) },
            TestContext.Current.CancellationToken);

        outcome.IsValid.Should().BeTrue();
        var assertion = fixture.Api.TokenRequests[0].Split("assertion=")[1];
        var claims = JsonDocument.Parse(Convert.FromBase64String(Pad(assertion.Split('.')[1]))).RootElement;
        (claims.GetProperty("sub").GetString(), claims.GetProperty("scope").GetString()).Should().Be(("dana@example.com", GoogleDriveConnector.ReadScope));
        fixture.Api.TokenRequests[1].Should().Contain("client_secret=installed-app-secret");
        credential.Account.Should().Be("dana@example.com");
        ((IOAuthConnector)fixture.Connector).OAuth.AuthorizationEndpoint.Query.Should().Contain("access_type=offline");
    }

    private static string Pad(string value)
    {
        var text = Uri.UnescapeDataString(value).Replace('-', '+').Replace('_', '/');
        return text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '=');
    }
}

/// <summary>Confluence (WP-8.4): a page mapped, the CQL of a space and a time, the body as HTML.</summary>
[Trait("Category", "Unit")]
public sealed class ConfluenceMappingTests
{
    [Fact]
    public async Task A_page__becomes_an_html_document_with_its_space_author_version_and_address()
    {
        var fixture = new ConfluenceFixture();
        fixture.Api.Put("p1", "Body & text");

        var item = (await Sync.AllAsync(fixture.Connector, fixture.Config)).Single();
        var html = await Sync.TextAsync(await fixture.Connector.FetchAsync(fixture.Config, item.Reference, TestContext.Current.CancellationToken));

        (item.Name, item.Path, item.Reference.Version, item.Metadata["author"], item.Metadata["space"]).Should().Be(("Title of p1.html", "/DOC", "1", "Dana", "DOC"));
        item.Url!.AbsoluteUri.Should().Be("https://wiki.example/wiki/spaces/DOC/pages/p1");
        html.Should().Contain("<h1>Title of p1</h1>").And.Contain("<p>Body & text</p>");
        fixture.Api.Requests[0].Headers.Authorization!.Scheme.Should().Be("Basic");
    }

    [Fact]
    public void The_search__asks_for_pages_and_posts_of_a_space_changed_since_a_time__oldest_first()
    {
        ConfluenceConnector.Cql("DOC", new DateTimeOffset(2026, 12, 4, 9, 30, 45, TimeSpan.Zero))
            .Should().Be("type in (page, blogpost) and space = \"DOC\" and lastmodified >= \"2026-12-04 09:30\" order by lastmodified asc");
        ConfluenceConnector.Cql(null, null).Should().Be("type in (page, blogpost) order by lastmodified asc");
    }
}

/// <summary>Notion (WP-8.4): a page as Markdown with its properties and blocks, rich text, and the version header.</summary>
[Trait("Category", "Unit")]
public sealed class NotionMappingTests
{
    [Fact]
    public async Task A_page__becomes_markdown_of_its_title_properties_and_blocks()
    {
        var fixture = new NotionFixture();
        fixture.Api.Put("n1", "The body.");

        var item = (await Sync.AllAsync(fixture.Connector, fixture.Config)).Single();
        var markdown = await Sync.TextAsync(await fixture.Connector.FetchAsync(fixture.Config, item.Reference, TestContext.Current.CancellationToken));

        (item.Name, item.MediaType).Should().Be(("Title of n1.md", "text/markdown"));
        markdown.Should().Be("# Title of n1\n\n- **Status**: Done\n\n## Section\n\nThe body.\n");
        fixture.Api.Requests.Should().OnlyContain(request => request.Headers.GetValues("Notion-Version").Single() == NotionConnector.ApiVersion);
    }

    [Theory]
    [InlineData("""{"type":"to_do","to_do":{"checked":true,"rich_text":[{"plain_text":"Done"}]}}""", "- [x] Done\n")]
    [InlineData("""{"type":"code","code":{"language":"csharp","rich_text":[{"plain_text":"var x = 1;"}]}}""", "```csharp\nvar x = 1;\n```\n\n")]
    [InlineData("""{"type":"divider","divider":{}}""", "---\n\n")]
    [InlineData("""{"type":"child_page","child_page":{"title":"Sub"}}""", "- Sub\n")]
    [InlineData("""{"type":"bookmark","bookmark":{"url":"https://x.example"}}""", "<https://x.example>\n\n")]
    [InlineData("""{"type":"image","image":{"type":"external","external":{"url":"https://x.example/a.png"},"caption":[]}}""", "![](https://x.example/a.png)\n\n")]
    [InlineData("""{"type":"quote","quote":{"rich_text":[{"plain_text":"Q","annotations":{"bold":true,"italic":false,"code":false}}]}}""", "> **Q**\n\n")]
    public void A_block__is_written_as_markdown(string block, string markdown) =>
        NotionConnector.Block(JsonDocument.Parse(block).RootElement, 0).Should().Be(markdown);

    [Fact]
    public void Properties_and_links__are_read_as_text()
    {
        var rich = JsonDocument.Parse("""[{"plain_text":"site","href":"https://x.example","annotations":{"code":true}}]""").RootElement;
        NotionConnector.RichText(rich).Should().Be("[`site`](https://x.example)");
        NotionConnector.PropertyText(JsonDocument.Parse("""{"type":"multi_select","multi_select":[{"name":"a"},{"name":"b"}]}""").RootElement).Should().Be("a, b");
        NotionConnector.PropertyText(JsonDocument.Parse("""{"type":"checkbox","checkbox":true}""").RootElement).Should().Be("yes");
        NotionConnector.PropertyText(JsonDocument.Parse("""{"type":"date","date":{"start":"2026-12-01","end":"2026-12-02"}}""").RootElement).Should().Be("2026-12-01 – 2026-12-02");
        NotionConnector.PropertyText(JsonDocument.Parse("""{"type":"formula","formula":{}}""").RootElement).Should().BeNull();
    }
}

/// <summary>GitHub (WP-8.4): files by extension and folder, issues and pull requests as Markdown, an app installation's token and the rate limit.</summary>
[Trait("Category", "Unit")]
public sealed class GitHubMappingTests
{
    [Fact]
    public async Task The_repository__gives_its_files_by_extension_and_its_issues_and_pull_requests()
    {
        var fixture = new GitHubFixture();
        fixture.Api.Put("guide", "content of guide");
        var config = Sync.With(fixture.Config, new { owner = "octo", repository = "docs", apiEndpoint = "https://gh.example/" });

        var items = await Sync.AllAsync(fixture.Connector, config);
        var issue = await Sync.TextAsync(await fixture.Connector.FetchAsync(config, new SourceItemRef("issue/1"), TestContext.Current.CancellationToken));
        var scoped = await Sync.AllAsync(fixture.Connector, Sync.With(fixture.Config, new { owner = "octo", repository = "docs", apiEndpoint = "https://gh.example/", issues = false, scope = new { path = "other" } }));

        items.Select(item => item.Reference.ExternalId).Should().Equal("file/docs/guide.md", "issue/1", "pull/2");
        var file = items[0];
        (file.Name, file.Path, file.Reference.Version, file.Url!.AbsoluteUri).Should().Be(("guide.md", "/docs", "sha-guide-1", "https://github.com/octo/docs/blob/main/docs/guide.md"));
        (items[2].Name, items[2].Path, items[2].Metadata["author"]).Should().Be(("#2 Fix the index.md", "/pulls", "dana"));
        issue.Should().Be("# Typo (#1)\n\n*Issue by lee, closed, opened 2026-11-30T10:00:00Z*\n\nThere is a typo.\n\n## Comments\n\n**dana** (2026-12-01T10:00:00Z):\n\nFixed.\n");
        scoped.Should().BeEmpty();
    }

    [Fact]
    public async Task An_app_installation__makes_its_token_from_the_private_key__once()
    {
        var fixture = new GitHubFixture();
        using var rsa = RSA.Create(2048);
        var app = JsonSerializer.Serialize(new { appId = "12", installationId = "7", privateKey = rsa.ExportPkcs8PrivateKeyPem() });
        var config = await Sync.SignedInAsync(fixture, ConnectorAuthMethod.ServiceAccount, app, new { owner = "octo", repository = "docs", apiEndpoint = "https://gh.example/", issues = false });

        await Sync.AllAsync(fixture.Connector, config);
        await Sync.AllAsync(fixture.Connector, config);

        var tokens = fixture.Api.Requests.Where(request => request.RequestUri!.AbsolutePath == "/app/installations/7/access_tokens").ToList();
        tokens.Should().ContainSingle();
        fixture.Api.Requests.Last().Headers.Authorization!.Parameter.Should().Be("ghs-1");
    }

    [Fact]
    public async Task The_spent_rate_limit__is_the_source_asking_to_wait_until_it_resets()
    {
        var fixture = new GitHubFixture();
        fixture.Api.ThrottleNext = TimeSpan.FromSeconds(30);
        var syncing = async () => await Sync.AllAsync(fixture.Connector, fixture.Config);
        var invalid = await fixture.Connector.ValidateAsync(new ConnectorConfig(JsonSerializer.SerializeToElement(new { apiEndpoint = "nowhere" })), TestContext.Current.CancellationToken);

        (await syncing.Should().ThrowAsync<ThrottledPortException>()).Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(30));
        invalid.Issues.Select(issue => issue.Field).Should().BeEquivalentTo("owner", "repository", "apiEndpoint");
    }
}

/// <summary>Live smoke tests against real tenants, run only where their credentials are given in the environment.</summary>
[Trait("Category", "Live")]
public sealed class ProductivityLiveTests
{
    [Fact]
    public async Task GitHub__lists_a_public_repository_read_only()
    {
        if (Environment.GetEnvironmentVariable("PRISMRAG_LIVE_GITHUB_REPOSITORY") is not { Length: > 0 } repository)
        {
            return;
        }

        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Infrastructure.Http.GuardedHttpServiceCollectionExtensions.AddGuardedHttp(services, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        await using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        var clients = (Infrastructure.Http.IGuardedHttpClientFactory)provider.GetService(typeof(Infrastructure.Http.IGuardedHttpClientFactory))!;
        var parts = repository.Split('/');
        var connector = new GitHubConnector(clients, new Testing.Plugins.InMemorySecretStore(), TimeProvider.System);

        var outcome = await connector.ValidateAsync(new ConnectorConfig(JsonSerializer.SerializeToElement(new { owner = parts[0], repository = parts[1], issues = false })), TestContext.Current.CancellationToken);

        outcome.IsValid.Should().BeTrue(string.Join("; ", outcome.Issues.Select(issue => issue.Message)));
    }
}
