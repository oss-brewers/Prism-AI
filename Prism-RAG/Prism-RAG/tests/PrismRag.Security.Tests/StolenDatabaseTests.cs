using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Plugins.Secrets.DataProtection;
using PrismRag.SharedKernel;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Security.Tests;

/// <summary>
/// A stolen database yields no working credential (threat T2, NFR-SEC-004, NFR-SEC-005): the host runs with the Data
/// Protection secret store and a key-encryption key for it and for the hosts' own key ring, as production does; an API key, an embed token, a session, a
/// password and a model provider's key are made; then every row of every table is read as text, as a dump holds it, and
/// none of them is found, in plain text, in hexadecimal or in base64. What is stored in their place does not work.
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
            ["PrismRag:Plugins:Load:Enabled:1"] = SecretsDataProtectionPlugin.PluginId,
            ["PrismRag:Plugins:SecretStore:Provider"] = SecretsDataProtectionPlugin.ProviderKey,
            ["PrismRag:Plugins:SecretStore:Options:ConnectionString"] = SecurityHostOptions.DatabasePlaceholder,
            ["PrismRag:Plugins:SecretStore:Options:KeyEncryption"] = nameof(KeyEncryption.Key),
            ["PrismRag:Plugins:SecretStore:Options:Key"] = _keyEncryptionKey,

            // The hosts' own key ring, with the same key, as PrismRag:Security:KeyEncryptionKeyFile gives both in production.
            ["PrismRag:Identity:DataProtection:KeyEncryption"] = "Key",
            ["PrismRag:Identity:DataProtection:Key"] = _keyEncryptionKey,
        },
    });

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_dump__holds_no_usable_credential()
    {
        await _host.AdministratorAsync();
        var owner = await _host.SignUpAsync("victim");
        var workspace = await SecurityHost.PersonalWorkspaceAsync(owner);
        var apiKey = (await SecurityHost.ReadAsync<CreatedApiKeyResponse>(await owner.SendAsync(HttpMethod.Post, "/api/v1/api-keys", new CreateApiKeyRequest("stolen", ["datasets:read"]), workspace))).Secret;
        // The provider's key goes to the secret store.
        _ = await ModelSeeds.InstanceAsync(owner, workspace);
        var embedToken = await EmbedTokenAsync(owner, workspace);
        var session = await SessionCookieAsync(owner);

        var credentials = new Dictionary<string, string>
        {
            ["the API key"] = apiKey,
            // prismrag_<prefix>_<secret>: the secret's own alphabet holds '_', so it is what follows the second separator.
            ["the API key's secret part"] = apiKey.Split('_', 3)[2],
            ["the embed token"] = embedToken,
            ["the session cookie"] = session,
            ["the password"] = SecurityHost.Password,
            ["the model provider's key"] = ScriptedModelProvider.ValidKey,
            ["the key-encryption key"] = _keyEncryptionKey,
        };
        var dump = await DumpAsync();

        dump.Length.Should().BeGreaterThan(10_000, "the dump holds the platform's rows");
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
        await ModelSeeds.InstanceAsync(owner, await SecurityHost.PersonalWorkspaceAsync(owner));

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
        // The session cookie, the anti-forgery tokens and the embed tokens are sealed with the hosts' own Data Protection,
        // whose key ring is in the database (D-R1-01): a dump must not hold what forges them.
        var owner = await _host.SignUpAsync("cookies");
        _ = await SessionCookieAsync(owner);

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
        var apiKey = (await SecurityHost.ReadAsync<CreatedApiKeyResponse>(await owner.SendAsync(HttpMethod.Post, "/api/v1/api-keys", new CreateApiKeyRequest("hashed", ["datasets:read"]), workspace))).Secret;
        var prefix = apiKey.Split('_')[1];
        var stored = await RowsAsync($"SELECT key_hash FROM api_keys WHERE prefix = '{prefix}'");

        using var client = _host.App.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        foreach (var forged in new[] { $"prismrag_{prefix}_{stored.Single()}", stored.Single() })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/datasets");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", forged);
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a stored hash is no key");
        }

        using var genuine = new HttpRequestMessage(HttpMethod.Get, "/api/v1/datasets");
        genuine.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiKey);
        using var accepted = await client.SendAsync(genuine, TestContext.Current.CancellationToken);
        accepted.StatusCode.Should().Be(HttpStatusCode.OK, "the key itself works, so the refusal is the hash's");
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

    private async Task<string> EmbedTokenAsync(Caller owner, SharedKernel.Ids.WorkspaceId workspace)
    {
        await using var scope = _host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(workspace, owner.User, WorkspaceRole.Owner);
        var issued = await scope.ServiceProvider.GetRequiredService<IEmbedTokens>().IssueAsync(owner.User, workspace, new IssueEmbedTokenRequest("assistant", "ast_stolen", ["https://shop.example.com"], TimeProvider.System.GetUtcNow().AddHours(1)), TestContext.Current.CancellationToken);
        issued.IsSuccess.Should().BeTrue(issued.IsFailure ? issued.Error.Message : string.Empty);
        return issued.Value.Token;
    }

    // The value of the session cookie of a new sign-in.
    private async Task<string> SessionCookieAsync(Caller owner)
    {
        using var client = _host.App.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        using var antiforgery = await client.GetAsync(new Uri("/api/v1/auth/antiforgery", UriKind.Relative), TestContext.Current.CancellationToken);
        var token = (await antiforgery.Content.ReadFromJsonAsync<AntiforgeryResponse>(TestContext.Current.CancellationToken))!.Token;
        using var signIn = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/sign-in") { Content = JsonContent.Create(new SignInRequest(owner.Email, SecurityHost.Password)) };
        signIn.Headers.Add("X-CSRF-TOKEN", token);
        signIn.Headers.Add("Cookie", antiforgery.Headers.GetValues("Set-Cookie").Select(cookie => cookie.Split(';')[0]).Single(cookie => cookie.StartsWith("__Host-prismrag_antiforgery=", StringComparison.Ordinal)));
        using var response = await client.SendAsync(signIn, TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("__Host-prismrag_session=", StringComparison.Ordinal));
        return Uri.UnescapeDataString(cookie.Split(';')[0]["__Host-prismrag_session=".Length..]);
    }
}
