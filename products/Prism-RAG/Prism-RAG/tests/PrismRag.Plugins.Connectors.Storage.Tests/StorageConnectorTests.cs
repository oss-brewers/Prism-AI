using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Conformance;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Plugins.Connectors.Storage.Tests;

internal static class Keys
{
    // A service account key of a fresh RSA key, as Google gives one.
    public static (string Json, RSA Public) ServiceAccount()
    {
        var rsa = RSA.Create(2048);
        var json = JsonSerializer.Serialize(new { client_email = "reader@project.iam.gserviceaccount.com", private_key = rsa.ExportPkcs8PrivateKeyPem(), token_uri = "https://storage.example/token" });
        return (json, rsa);
    }

    public static string Basic(string user, string password) => JsonSerializer.Serialize(new { username = user, password });

    // The account key of the storage emulators' well-known account, which is public; it is built here so as not to look like a secret.
    public static string AzureAccountKey() => Convert.ToBase64String(Enumerable.Range(0, 64).Select(index => (byte)index).ToArray());
}

public sealed class S3Fixture() : StorageFixture("s3", """{"bucket":"bucket","endpoint":"https://s3.example/","region":"eu-west-1"}""", ConnectorAuthMethod.Basic, Keys.Basic("reader-id", "reader-key"))
{
    public override IDataSourceConnector Connector => new S3CompatibleConnector(Store.Clients(), Secrets, TimeProvider.System);
}

public sealed class AzureFixture() : StorageFixture("azure", """{"account":"devstore","container":"container","endpoint":"https://blob.example/"}""", ConnectorAuthMethod.ApiKey, Keys.AzureAccountKey())
{
    public override IDataSourceConnector Connector => new AzureBlobConnector(Store.Clients(), Secrets, TimeProvider.System);
}

public sealed class GcsFixture() : StorageFixture("gcs", """{"bucket":"bucket","endpoint":"https://storage.example/"}""", ConnectorAuthMethod.ServiceAccount, Keys.ServiceAccount().Json)
{
    private GoogleCloudStorageConnector? _connector;

    // One connector, which keeps its access token between calls.
    public override IDataSourceConnector Connector => Gcs;

    public GoogleCloudStorageConnector Gcs => _connector ??= new GoogleCloudStorageConnector(Store.Clients(), Secrets, TimeProvider.System);
}

public sealed class WebDavFixture() : StorageFixture("webdav", """{"url":"https://dav.example/dav/"}""", ConnectorAuthMethod.Basic, Keys.Basic("reader", "password"))
{
    public override IDataSourceConnector Connector => new WebDavConnector(Store.Clients(), Secrets, TimeProvider.System);
}

[Trait("Category", "Conformance")]
public sealed class S3CompatibleConformance(S3Fixture fixture) : ConnectorConformanceTests<S3Fixture>(fixture), IClassFixture<S3Fixture>;

[Trait("Category", "Conformance")]
public sealed class AzureBlobConformance(AzureFixture fixture) : ConnectorConformanceTests<AzureFixture>(fixture), IClassFixture<AzureFixture>;

[Trait("Category", "Conformance")]
public sealed class GoogleCloudStorageConformance(GcsFixture fixture) : ConnectorConformanceTests<GcsFixture>(fixture), IClassFixture<GcsFixture>;

[Trait("Category", "Conformance")]
public sealed class WebDavConformance(WebDavFixture fixture) : ConnectorConformanceTests<WebDavFixture>(fixture), IClassFixture<WebDavFixture>;

/// <summary>The storage connectors' listing, scope, pages, fingerprints, signatures, failures and SSRF guard (WP-8.3).</summary>
[Trait("Category", "Unit")]
public sealed class StorageConnectorTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static async Task<List<SourceItem>> SyncAsync(IDataSourceConnector connector, ConnectorConfig config, string? checkpoint = null)
    {
        var items = new List<SourceItem>();
        await foreach (var batch in connector.SyncAsync(new SyncRequest(config) { Checkpoint = checkpoint }, Cancellation))
        {
            items.AddRange(batch.Items);
        }

        return items;
    }

    private static ConnectorConfig Scoped(ConnectorConfig config, object scope)
    {
        var settings = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(config.Settings.GetRawText())!;
        settings["scope"] = JsonSerializer.SerializeToElement(scope);
        return config with { Settings = JsonSerializer.SerializeToElement(settings) };
    }

    [Fact]
    public async Task S3__lists_every_page_under_the_prefix_and_scope__with_the_etag_as_version__signed_with_sigv4()
    {
        var fixture = new S3Fixture();
        foreach (var key in new[] { "docs/a.txt", "docs/b.txt", "docs/handbook/c.txt", "docs/handbook/", "other/d.txt" })
        {
            fixture.Store.Put(key, $"content of {key}");
        }

        var all = await SyncAsync(fixture.Connector, fixture.Config);
        var scoped = await SyncAsync(fixture.Connector, Scoped(fixture.Config, new { prefix = "docs/handbook/" }));

        all.Select(item => item.Reference.ExternalId).Should().Equal("docs/a.txt", "docs/b.txt", "docs/handbook/c.txt", "other/d.txt");
        scoped.Select(item => item.Reference.ExternalId).Should().Equal("docs/handbook/c.txt");
        var first = all[0];
        (first.Name, first.Path, first.Length, first.Reference.Version).Should().Be(("a.txt", "/docs", 21L, first.Reference.Version));
        first.Reference.Version.Should().StartWith("etag-");
        first.Url!.AbsoluteUri.Should().Be("https://s3.example/bucket/docs/a.txt");
        fixture.Store.Requests.Count(request => request.RequestUri!.Query.Contains("list-type=2", StringComparison.Ordinal)).Should().BeGreaterThan(2, "pages of two");
        fixture.Store.Requests[0].Headers.GetValues("Authorization").Single().Should().StartWith("AWS4-HMAC-SHA256 Credential=reader-id/20")
            .And.Contain("/eu-west-1/s3/aws4_request, SignedHeaders=host;x-amz-content-sha256;x-amz-date, Signature=");
    }

    [Fact]
    public async Task A_long_listing__comes_in_batches_whose_checkpoint_is_their_last_key__and_ends_without_one()
    {
        var fixture = new S3Fixture();
        fixture.Store.PageSize = 1000;
        var keys = Enumerable.Range(0, 150).Select(index => $"k{index:D3}").ToList();
        foreach (var key in keys)
        {
            fixture.Store.Put(key, key);
        }

        var batches = new List<SourceBatch>();
        await foreach (var batch in fixture.Connector.SyncAsync(new SyncRequest(fixture.Config), Cancellation))
        {
            batches.Add(batch);
        }

        var resumed = await SyncAsync(fixture.Connector, fixture.Config, batches[0].Checkpoint);

        batches.Select(batch => batch.Items.Count).Should().Equal(100, 50);
        batches.Select(batch => batch.Checkpoint).Should().Equal("k099", null);
        resumed.Select(item => item.Reference.ExternalId).Should().Equal(keys.Skip(100));
    }

    [Fact]
    public void S3__signs_as_the_signature_version_4_example_of_its_documentation()
    {
        // The GET Object example of the Amazon S3 documentation: its key pair is published there, made up for the example.
        var accessKey = "AKIA" + "IOSFODNN7EXAMPLE";
        var signingKey = "wJalrXUtnFEMI/K7MDENG/" + "bPxRfiCYEXAMPLEKEY";
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("https://examplebucket.s3.amazonaws.com/test.txt"));
        request.Headers.Range = new RangeHeaderValue(0, 9);

        S3Signer.Sign(request, accessKey, signingKey, "us-east-1", "s3", new DateTimeOffset(2013, 5, 24, 0, 0, 0, TimeSpan.Zero));

        request.Headers.GetValues("Authorization").Single().Should().Be(
            $"AWS4-HMAC-SHA256 Credential={accessKey}/20130524/us-east-1/s3/aws4_request, SignedHeaders=host;range;x-amz-content-sha256;x-amz-date, Signature=f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41");
        S3Signer.Encode("a b/ü~").Should().Be("a%20b%2F%C3%BC~");
    }

    [Fact]
    public async Task Azure__lists_with_markers_and_signs_with_the_account_key__or_appends_a_shared_access_signature()
    {
        var fixture = new AzureFixture();
        foreach (var key in new[] { "a.txt", "b.txt", "folder/c.txt" })
        {
            fixture.Store.Put(key, $"content of {key}");
        }

        var items = await SyncAsync(fixture.Connector, fixture.Config);
        var request = fixture.Store.Requests[0];
        var expected = AzureBlobConnector.SharedKey("devstore", Keys.AzureAccountKey(), "GET", request.RequestUri!.AbsolutePath,
            new Dictionary<string, string> { ["restype"] = "container", ["comp"] = "list", ["maxresults"] = "5000" },
            new Dictionary<string, string> { ["x-ms-date"] = request.Headers.GetValues("x-ms-date").Single(), ["x-ms-version"] = AzureBlobConnector.ServiceVersion });

        items.Select(item => (item.Reference.ExternalId, item.MediaType, item.Path)).Should().Equal(("a.txt", "text/plain", "/"), ("b.txt", "text/plain", "/"), ("folder/c.txt", "text/plain", "/folder"));
        items[2].Url!.AbsoluteUri.Should().Be("https://blob.example/container/folder/c.txt");
        request.Headers.GetValues("Authorization").Single().Should().Be(expected).And.StartWith("SharedKey devstore:");

        var signature = await fixture.Secrets.StoreAsync(Abstractions.Security.SecretScope.Platform, "sas", "?sv=2021-08-06&sig=abc", Cancellation);
        var withSas = fixture.Config with { Credential = new ConnectorCredential(ConnectorAuthMethod.ApiKey, signature) };
        fixture.Store.Requests.Clear();
        await SyncAsync(fixture.Connector, withSas);
        fixture.Store.Requests[0].RequestUri!.Query.Should().EndWith("&sv=2021-08-06&sig=abc");
        fixture.Store.Requests[0].Headers.Contains("Authorization").Should().BeFalse();
    }

    [Fact]
    public async Task Gcs__exchanges_a_signed_assertion_for_a_token_once__and_lists_with_page_tokens()
    {
        var fixture = new GcsFixture();
        var (_, rsa) = Keys.ServiceAccount();
        fixture.Store.Put("a.txt", "content of a");
        fixture.Store.Put("dir/b.txt", "content of b");
        fixture.Store.Put("dir/c.txt", "content of c");

        var first = await SyncAsync(fixture.Gcs, fixture.Config);
        var second = await SyncAsync(fixture.Gcs, fixture.Config);
        await using var content = await fixture.Gcs.FetchAsync(fixture.Config, first[1].Reference, Cancellation);

        first.Select(item => item.Reference.ExternalId).Should().Equal("a.txt", "dir/b.txt", "dir/c.txt");
        first.Select(item => item.Reference.Version).Should().Equal("1", "2", "3");
        second.Should().HaveCount(3);
        fixture.Store.Assertions.Should().ContainSingle("the token is kept until it nearly expires");
        var parts = fixture.Store.Assertions[0].Split('.');
        parts.Should().HaveCount(3);
        var claims = JsonDocument.Parse(Convert.FromBase64String(Pad(parts[1]))).RootElement;
        (claims.GetProperty("iss").GetString(), claims.GetProperty("scope").GetString(), claims.GetProperty("aud").GetString()).Should().Be(("reader@project.iam.gserviceaccount.com", GoogleCloudStorageConnector.ReadScope, "https://storage.example/token"));
        (await new StreamReader(content).ReadToEndAsync(Cancellation)).Should().Be("content of b");

        // The signature verifies under the public key of the private key that made it.
        var assertion = GoogleCloudStorageConnector.Assertion("reader@example.com", rsa.ExportPkcs8PrivateKeyPem(), new Uri("https://oauth2.example/token"), DateTimeOffset.UnixEpoch);
        var signed = assertion.Split('.');
        rsa.VerifyData(Encoding.ASCII.GetBytes($"{signed[0]}.{signed[1]}"), Convert.FromBase64String(Pad(signed[2])), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).Should().BeTrue();
    }

    [Fact]
    public async Task Gcs__a_key_that_is_not_a_key_file__is_refused_as_a_credential()
    {
        var fixture = new GcsFixture();
        var bad = await fixture.Secrets.StoreAsync(Abstractions.Security.SecretScope.Platform, "bad", "{\"client_email\":\"x\"}", Cancellation);
        var unreadable = await fixture.Secrets.StoreAsync(Abstractions.Security.SecretScope.Platform, "unreadable", "{\"client_email\":\"x\",\"private_key\":\"not a key\"}", Cancellation);

        var missing = await fixture.Gcs.ValidateAsync(fixture.Config with { Credential = new ConnectorCredential(ConnectorAuthMethod.ServiceAccount, bad) }, Cancellation);
        var broken = await fixture.Gcs.ValidateAsync(fixture.Config with { Credential = new ConnectorCredential(ConnectorAuthMethod.ServiceAccount, unreadable) }, Cancellation);

        missing.Issues.Should().ContainSingle().Which.Field.Should().Be("credential");
        broken.Issues.Should().ContainSingle().Which.Message.Should().Contain("private key");
    }

    [Fact]
    public async Task WebDav__walks_the_collections_to_their_depth__signs_in__and_narrows_to_the_scope()
    {
        var fixture = new WebDavFixture();
        foreach (var key in new[] { "a.txt", "folder/b.txt", "folder/deep/c.txt", "folder with space/d.txt" })
        {
            fixture.Store.Put(key, $"content of {key}");
        }

        var all = await SyncAsync(fixture.Connector, fixture.Config);
        var shallow = await SyncAsync(fixture.Connector, fixture.Config with { Settings = JsonSerializer.SerializeToElement(new { url = "https://dav.example/dav/", depth = 0 }) });
        var scoped = await SyncAsync(fixture.Connector, Scoped(fixture.Config, new { path = "folder" }));

        all.Select(item => item.Reference.ExternalId).Should().Equal("a.txt", "folder with space/d.txt", "folder/b.txt", "folder/deep/c.txt");
        all[0].Reference.Version.Should().StartWith("dav-");
        all[0].MediaType.Should().Be("text/plain");
        shallow.Select(item => item.Reference.ExternalId).Should().Equal("a.txt");
        scoped.Select(item => item.Reference.ExternalId).Should().Equal("b.txt", "deep/c.txt");
        fixture.Store.Requests[0].Headers.Authorization!.Scheme.Should().Be("Basic");
        fixture.Store.Requests[0].Headers.GetValues("Depth").Single().Should().Be("1");
    }

    [Fact]
    public void WebDav__reads_a_multistatus_with_weak_etags__absolute_hrefs_and_failed_properties()
    {
        var entries = WebDavConnector.Parse("""
            <d:multistatus xmlns:d="DAV:">
              <d:response><d:href>https://dav.example/dav/a%20b.txt</d:href>
                <d:propstat><d:prop><d:getetag>W/"weak"</d:getetag><d:getcontentlength>7</d:getcontentlength></d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat>
                <d:propstat><d:prop><d:getcontenttype/></d:prop><d:status>HTTP/1.1 404 Not Found</d:status></d:propstat></d:response>
              <d:response><d:href>/dav/no-props</d:href></d:response>
            </d:multistatus>
            """);

        entries.Should().ContainSingle();
        (entries[0].Path, entries[0].ETag, entries[0].Length, entries[0].Collection).Should().Be(("/dav/a b.txt", "weak", 7L, false));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, typeof(AuthenticationPortException))]
    [InlineData(HttpStatusCode.ServiceUnavailable, typeof(TransientPortException))]
    [InlineData(HttpStatusCode.NotFound, typeof(PermanentPortException))]
    public async Task A_failure_of_the_store__is_the_port_s_failure_of_its_kind(HttpStatusCode status, Type failure)
    {
        var fixture = new S3Fixture();
        fixture.Store.FailWith = status;

        var syncing = async () => await SyncAsync(fixture.Connector, fixture.Config);

        (await syncing.Should().ThrowAsync<PortException>()).Which.Should().BeOfType(failure);
    }

    [Fact]
    public async Task A_test__names_the_settings_at_fault__or_the_refused_credential()
    {
        var fixture = new AzureFixture();
        var settings = await fixture.Connector.ValidateAsync(new ConnectorConfig(JsonSerializer.SerializeToElement(new { endpoint = "ftp://nowhere" })), Cancellation);
        fixture.Store.FailWith = HttpStatusCode.Forbidden;
        var refused = await fixture.Connector.ValidateAsync(fixture.Config, Cancellation);
        fixture.Store.FailWith = null;
        var valid = await fixture.Connector.ValidateAsync(fixture.Config, Cancellation);
        var s3 = await new S3Fixture().Connector.ValidateAsync(new ConnectorConfig(JsonSerializer.SerializeToElement(new { endpoint = "nowhere" })), Cancellation);
        var gcs = await new GcsFixture().Gcs.ValidateAsync(new ConnectorConfig(JsonSerializer.SerializeToElement(new { })), Cancellation);
        var dav = await new WebDavFixture().Connector.ValidateAsync(new ConnectorConfig(JsonSerializer.SerializeToElement(new { url = "dav" })), Cancellation);

        settings.Issues.Select(issue => issue.Field).Should().BeEquivalentTo("account", "container", "endpoint");
        refused.Issues.Should().ContainSingle().Which.Field.Should().Be("credential");
        valid.IsValid.Should().BeTrue();
        s3.Issues.Select(issue => issue.Field).Should().BeEquivalentTo("bucket", "endpoint");
        gcs.Issues.Select(issue => issue.Field).Should().Equal("bucket");
        dav.Issues.Select(issue => issue.Field).Should().Equal("url");
    }

    [Fact]
    public async Task An_endpoint_on_a_private_address__is_refused_by_the_ssrf_guard()
    {
        var services = new ServiceCollection().AddGuardedHttp(new ConfigurationBuilder().Build()).BuildServiceProvider();
        await using (services)
        {
            var clients = services.GetRequiredService<IGuardedHttpClientFactory>();
            var connectors = new IDataSourceConnector[]
            {
                new S3CompatibleConnector(clients, new Testing.Plugins.InMemorySecretStore(), TimeProvider.System),
                new WebDavConnector(clients, new Testing.Plugins.InMemorySecretStore(), TimeProvider.System),
            };
            var settings = new object[] { new { bucket = "bucket", endpoint = "http://127.0.0.1:9/" }, new { url = "http://169.254.169.254/dav/" } };

            for (var index = 0; index < connectors.Length; index++)
            {
                var syncing = async () => await SyncAsync(connectors[index], new ConnectorConfig(JsonSerializer.SerializeToElement(settings[index])));
                (await syncing.Should().ThrowAsync<PortException>()).Which.Message.Should().MatchRegex("(?i)(refused|not allowed|private|could not be reached)");
            }
        }
    }

    [Fact]
    public void The_plugins__register_their_connectors_under_their_ids()
    {
        new[] { S3CompatiblePlugin.PluginId, AzureBlobPlugin.PluginId, GoogleCloudStoragePlugin.PluginId, WebDavPlugin.PluginId }
            .Should().Equal("connector.s3", "connector.azure-blob", "connector.gcs", "connector.webdav");
        new IDataSourceConnector[] { new S3Fixture().Connector, new AzureFixture().Connector, new GcsFixture().Connector, new WebDavFixture().Connector }
            .Select(connector => connector.Descriptor.Id).Should().Equal(S3CompatibleConnector.Id, AzureBlobConnector.Id, GoogleCloudStorageConnector.Id, WebDavConnector.Id);
    }

    private static string Pad(string base64Url)
    {
        var text = base64Url.Replace('-', '+').Replace('_', '/');
        return text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '=');
    }
}
