using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Security;
using PrismRag.Access.Contracts;
using PrismRag.Plugins.Secrets.DataProtection;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace PrismRag.Security.Tests;

/// <summary>
/// A stolen database yields no working credential (threat T2, NFR-SEC-004, NFR-SEC-005): the host runs with the Data
/// Protection secret store and a key-encryption key for it and for the hosts' own key ring, as production does; the
/// credentials Prism-RAG keeps are made: an API key, a data source's credential (FR-CON-002), a webhook subscription's
/// signing secret, and a model provider's key for a Prism Gateway connection, which the gateway reads through Prism-RAG's
/// secret store (C2.2); then every row of every table is read as text, as a dump holds it, and none of them is found, in
/// plain text, in hexadecimal or in base64. What is stored in their place does not work.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed class StolenDatabaseTests(PostgresFixture server) : IAsyncLifetime
{
    private readonly string _keyEncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private SecurityHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await SecurityHost.StartAsync(server, new SecurityHostOptions
    {
        Plugins = [typeof(SecretsDataProtectionPlugin).Assembly],
        Schema = [.. SecretsSchema.Schema.Scripts.Select(script => script.Sql)],
        Settings = new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Load:Enabled:1"] = SecretsDataProtectionPlugin.PluginId,
            ["Prism:Rag:Plugins:SecretStore:Provider"] = SecretsDataProtectionPlugin.ProviderKey,
            ["Prism:Rag:Plugins:SecretStore:Options:ConnectionString"] = SecurityHostOptions.DatabasePlaceholder,
            ["Prism:Rag:Plugins:SecretStore:Options:KeyEncryption"] = nameof(KeyEncryption.Key),
            ["Prism:Rag:Plugins:SecretStore:Options:Key"] = _keyEncryptionKey,

            // The hosts' own key ring, with the same key, as Prism:Rag:Security:KeyEncryptionKeyFile gives both in production.
            ["Prism:Rag:Access:DataProtection:KeyEncryption"] = "Key",
            ["Prism:Rag:Access:DataProtection:Key"] = _keyEncryptionKey,
        },

        // A connector whose sources sign in with a key, so that a data source keeps a credential.
        Services = services => services.AddSingleton<IDataSourceConnector>(new FakeConnectorSource()),
    });

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_dump__holds_no_usable_credential()
    {
        await _host.AdministratorAsync();
        var owner = await _host.SignUpAsync("victim");
        var workspace = await SecurityHost.PersonalWorkspaceAsync(owner);
        var apiKey = (await SecurityHost.ReadAsync<CreatedApiKeyResponse>(await owner.SendAsync(HttpMethod.Post, "/rag/v1/api-keys", new CreateApiKeyRequest("stolen", ["datasets:read"]), workspace))).Secret;
        var sourceKey = $"source-key-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}";
        await DataSourceAsync(owner, workspace, sourceKey);
        var signing = await WebhookSigningSecretAsync(owner, workspace);
        var providerKey = $"provider-key-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))}";
        await GatewayCredentialAsync(workspace, providerKey);

        var credentials = new Dictionary<string, string>
        {
            ["the API key"] = apiKey,
            // prk_<prefix>_<secret>: the secret's own alphabet holds '_', so it is what follows the second separator.
            ["the API key's secret part"] = apiKey.Split('_', 3)[2],
            ["the data source's key"] = sourceKey,
            ["the webhook subscription's signing secret"] = signing,
            ["the model provider's key of a Prism Gateway connection"] = providerKey,
            ["the key-encryption key"] = _keyEncryptionKey,
        };
        var dump = await DumpAsync();

        // The dump holds the rows that keep the credentials: the key's row is there, by the prefix it keeps in the clear.
        dump.Should().Contain(apiKey.Split('_', 3)[1], "the dump holds the platform's rows");
        foreach (var (what, value) in credentials)
        {
            foreach (var form in Forms(value))
            {
                dump.Contains(form, StringComparison.OrdinalIgnoreCase).Should().BeFalse($"{what} must not be in a dump of the database, in any form");
            }
        }
    }

    [Fact]
    public async Task The_secret_stores_key_ring__is_kept_encrypted_under_a_key_the_database_does_not_hold()
    {
        var owner = await _host.SignUpAsync("ring");
        await DataSourceAsync(owner, await SecurityHost.PersonalWorkspaceAsync(owner), "ring-source-key");

        var ring = await RowsAsync("SELECT xml FROM data_protection_keys");
        var secrets = await _host.ScalarAsync<long>("SELECT count(*) FROM secrets");

        secrets.Should().BeGreaterThan(0);
        ring.Should().NotBeEmpty().And.AllSatisfy(key =>
        {
            key.Should().Contain("<encryptedKey", "every key of the ring is encrypted with the key-encryption key");
            key.Should().NotContain("<masterKey", "no key of the ring is stored in the clear");
        });
    }

    [Fact]
    public async Task The_hosts_key_ring__is_kept_encrypted_under_a_key_the_database_does_not_hold()
    {
        // Passage handles are sealed with the hosts' own Data Protection, whose key ring is in the database (D-R1-01): a
        // dump must not hold what forges them.
        _ = _host.App.Services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>().CreateProtector("stolen-database").Protect("a handle"u8.ToArray());

        var ring = await RowsAsync("SELECT xml FROM host_data_protection_keys");

        ring.Should().NotBeEmpty().And.AllSatisfy(key =>
        {
            key.Should().Contain("<encryptedKey", "every key of the ring is encrypted with the key-encryption key");
            key.Should().NotContain("<masterKey", "no key of the ring is stored in the clear");
        });
    }

    [Fact]
    public async Task What_is_stored_in_place_of_a_key__does_not_work_as_one()
    {
        var owner = await _host.SignUpAsync("hashes");
        var workspace = await SecurityHost.PersonalWorkspaceAsync(owner);
        var apiKey = (await SecurityHost.ReadAsync<CreatedApiKeyResponse>(await owner.SendAsync(HttpMethod.Post, "/rag/v1/api-keys", new CreateApiKeyRequest("hashed", ["datasets:read"]), workspace))).Secret;
        var prefix = apiKey.Split('_')[1];
        var stored = await RowsAsync($"SELECT key_hash FROM api_keys WHERE prefix = '{prefix}'");

        using var client = _host.App.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        foreach (var forged in new[] { $"prk_{prefix}_{stored.Single()}", stored.Single() })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/rag/v1/datasets");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", forged);
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a stored hash is no key");
        }

        using var genuine = new HttpRequestMessage(HttpMethod.Get, "/rag/v1/datasets");
        genuine.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
        using var accepted = await client.SendAsync(genuine, TestContext.Current.CancellationToken);
        accepted.StatusCode.Should().Be(HttpStatusCode.OK, "the key itself works, so the refusal is the hash's");
    }

    // A data source of the fake connector that signs in with the key given, which the secret store keeps (FR-CON-002).
    private static async Task DataSourceAsync(Caller owner, TenantId workspace, string key)
    {
        using var created = await owner.SendAsync(HttpMethod.Post, "/rag/v1/data-sources", new { name = $"stolen-{IdFactory.System.NewGuid():N}", connectorId = "fake", settings = new { }, credential = new { method = "api_key", secret = key } }, workspace);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    // A webhook subscription, whose signing secret is shown once and kept in the secret store.
    private static async Task<string> WebhookSigningSecretAsync(Caller owner, TenantId workspace)
    {
        using var created = await owner.SendAsync(HttpMethod.Post, "/rag/v1/webhook-subscriptions", new { name = "Stolen", address = "https://receiver.example/hook", events = new[] { "document.ingested" } }, workspace);
        var body = await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        created.StatusCode.Should().Be(HttpStatusCode.Created, body);
        return System.Text.Json.JsonElement.Parse(body).GetProperty("secret").GetString()!;
    }

    // A tenant connection's provider key, kept in Prism-RAG's secret store as the gateway's connection references it, and
    // read back through the gateway's secret provider, as the gateway reads it when it signs a request (C2.2).
    private async Task GatewayCredentialAsync(TenantId workspace, string key)
    {
        await using var scope = _host.App.Services.CreateAsyncScope();
        var stored = await scope.ServiceProvider.GetRequiredService<ISecretStore>().StoreAsync(SecretScope.ForWorkspace(workspace), $"gateway/connection/{IdFactory.System.NewGuid():N}", key, TestContext.Current.CancellationToken);
        var read = await scope.ServiceProvider.GetRequiredService<Prism.Gateway.Hosting.ISecretProvider>().GetAsync(new Prism.Gateway.Hosting.SecretReference(stored.Value), workspace.ToString(), TestContext.Current.CancellationToken);
        read.Reveal().Should().Be(key, "the gateway reads the connection's key through the secret store");
    }

    // A value as plain text, as the hexadecimal of a bytea column, and as base64.
    private static IEnumerable<string> Forms(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        yield return value;
        yield return Convert.ToHexStringLower(bytes);
        yield return Convert.ToBase64String(bytes);
    }

    // Every row of every table of the database, as text: what a dump holds.
    private async Task<string> DumpAsync()
    {
        var tables = await RowsAsync("SELECT quote_ident(table_schema) || '.' || quote_ident(table_name) FROM information_schema.tables WHERE table_type = 'BASE TABLE' AND table_schema NOT IN ('pg_catalog', 'information_schema')");
        var dump = new StringBuilder();
        foreach (var table in tables)
        {
            foreach (var row in await RowsAsync($"SELECT t::text FROM {table} t"))
            {
                dump.AppendLine(row);
            }
        }

        return dump.ToString();
    }

    private async Task<List<string>> RowsAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_host.Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add(await reader.IsDBNullAsync(0, TestContext.Current.CancellationToken) ? string.Empty : reader.GetString(0));
        }

        return rows;
    }
}
