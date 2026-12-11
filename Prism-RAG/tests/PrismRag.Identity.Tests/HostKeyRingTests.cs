using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using PrismRag.Identity.Application;
using PrismRag.Identity.Contracts;
using PrismRag.Identity.Infrastructure;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Identity.Tests;

/// <summary>
/// The hosts' own Data Protection key ring is kept in the database (D-R1-01): two hosts on one database read each other's
/// session and anti-forgery cookies, a host started again reads the cookies it issued before, and the ring's keys are
/// stored encrypted with the key-encryption key. Each host has a content root of its own, as hosts on two machines have,
/// so the framework's default key ring and application name would set them apart.
/// </summary>
[Trait("Category", "Integration")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class HostKeyRingTests(PostgresFixture server)
{
    private const string Email = "priya@example.com";

    private const string Password = "a long enough passphrase";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Replicas__on_one_database__read_each_others_cookies__and_a_restarted_host_still_reads_them()
    {
        var database = await IdentityHarness.MigratedDatabaseAsync(server);
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var browser = new Cookies();

        await using (var first = await Replica.StartAsync(database, key))
        {
            await using (var scope = first.App.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(new RegisterUserCommand(Email, Password, "Priya"), Cancellation);
            }

            var token = await browser.AntiforgeryAsync(first);
            (await browser.SendAsync(first, HttpMethod.Post, "/api/v1/auth/sign-in", new SignInRequest(Email, Password), token)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            token = await browser.AntiforgeryAsync(first);

            await using (var second = await Replica.StartAsync(database, key))
            {
                var me = await browser.SendAsync(second, HttpMethod.Get, "/api/v1/me");
                var patched = await browser.SendAsync(second, HttpMethod.Patch, "/api/v1/me", new UpdateProfileRequest(Theme: "dark"), token);

                me.StatusCode.Should().Be(HttpStatusCode.OK, "the other replica reads the session cookie the first issued");
                patched.StatusCode.Should().Be(HttpStatusCode.OK, "the other replica reads the anti-forgery token the first issued");
            }
        }

        await using (var restarted = await Replica.StartAsync(database, key))
        {
            var me = await browser.SendAsync(restarted, HttpMethod.Get, "/api/v1/me");

            me.StatusCode.Should().Be(HttpStatusCode.OK, "a host started again reads the cookies issued before");
            (await me.Content.ReadFromJsonAsync<ProfileResponse>(Cancellation))!.Theme.Should().Be("dark");
        }

        var ring = await KeyRingAsync(database);
        ring.Should().NotBeEmpty();
        ring.Should().OnlyContain(xml => xml.Contains("keyEncryptionKey=", StringComparison.Ordinal) && !xml.Contains("<masterKey", StringComparison.Ordinal), "the keys are stored encrypted with the key-encryption key");
    }

    private static async Task<List<string>> KeyRingAsync(string database)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand($"SELECT xml FROM {HostKeyRing.Table}", connection);
        await using var reader = await command.ExecuteReaderAsync(Cancellation);
        var rows = new List<string>();
        while (await reader.ReadAsync(Cancellation))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    /// <summary>The Identity module on a test server, with a content root of its own, on the given database.</summary>
    private sealed class Replica : IAsyncDisposable
    {
        private readonly DirectoryInfo _contentRoot;

        private Replica(WebApplication app, DirectoryInfo contentRoot)
        {
            App = app;
            _contentRoot = contentRoot;
        }

        public WebApplication App { get; }

        public static async Task<Replica> StartAsync(string database, string key)
        {
            var contentRoot = Directory.CreateTempSubdirectory("prismrag-replica-");
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test", ContentRootPath = contentRoot.FullName });
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:prismrag"] = database,
                ["PrismRag:Identity:Registration"] = "Open",
                ["PrismRag:Identity:DataProtection:KeyEncryption"] = "Key",
                ["PrismRag:Identity:DataProtection:Key"] = key,
            });
            builder.Services.AddProblemDetails();
            builder.Services.AddPrismRagTenancy();
            builder.Services.AddPrismRagPersistence(builder.Configuration, checkSchemaVersion: false);
            builder.Services.AddIdentityModule(builder.Configuration, builder.Environment);
            builder.Services.Replace(ServiceDescriptor.Singleton<IEmailSender>(new RecordingEmailSender(configured: false)));
            var app = builder.Build();
            app.UseAuthentication();
            app.UseMiddleware<WorkspaceResolutionMiddleware>();
            app.UseAuthorization();
            app.MapIdentityEndpoints();
            await app.StartAsync(Cancellation);
            return new Replica(app, contentRoot);
        }

        public async ValueTask DisposeAsync()
        {
            await App.StopAsync(Cancellation);
            await App.DisposeAsync();
            _contentRoot.Delete(recursive: true);
        }
    }

    /// <summary>A browser's cookies, sent to whichever replica a request reaches, as behind a load balancer.</summary>
    private sealed class Cookies
    {
        private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);

        public async Task<string> AntiforgeryAsync(Replica replica)
        {
            var response = await SendAsync(replica, HttpMethod.Get, "/api/v1/auth/antiforgery");
            return (await response.Content.ReadFromJsonAsync<AntiforgeryResponse>(Cancellation))!.Token;
        }

        public async Task<HttpResponseMessage> SendAsync(Replica replica, HttpMethod method, string path, object? body = null, string? antiforgery = null)
        {
            using var client = replica.App.GetTestClient();
            client.BaseAddress = new Uri("https://localhost");
            using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
            if (_cookies.Count > 0)
            {
                request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(cookie => $"{cookie.Key}={cookie.Value}")));
            }

            if (antiforgery is not null)
            {
                request.Headers.Add("X-CSRF-TOKEN", antiforgery);
            }

            var response = await client.SendAsync(request, Cancellation);
            await response.Content.LoadIntoBufferAsync(Cancellation);
            foreach (var header in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
            {
                var pair = header.Split(';')[0];
                var separator = pair.IndexOf('=', StringComparison.Ordinal);
                _cookies[pair[..separator]] = pair[(separator + 1)..];
            }

            return response;
        }
    }
}

/// <summary>The settings of the hosts' key ring, and production's refusal of a ring stored unencrypted (D-R1-01).</summary>
[Trait("Category", "Unit")]
public sealed class HostKeyRingSettingsTests
{
    private const string NeverOpened = "Host=localhost;Database=never_opened";

    [Fact]
    public void Production__without_a_key_encryption_key__refuses_to_start_naming_the_settings()
    {
        var services = new ServiceCollection();
        services.AddLogging();

        var act = () => services.AddIdentityModule(Configuration(), new TestEnvironment("Production"));

        act.Should().Throw<InvalidOperationException>().WithMessage("The hosts' Data Protection key ring*unencrypted*PrismRag:Identity:DataProtection:KeyEncryption*");
    }

    [Theory]
    [InlineData("not base64!", "*PrismRag:Identity:DataProtection:Key setting is not base64*")]
    [InlineData("AAAA", "*PrismRag:Identity:DataProtection:Key setting must be 32 bytes*")]
    public void Key__that_is_not_32_bytes_of_base64__is_refused_naming_the_setting(string key, string message)
    {
        var services = new ServiceCollection();

        var act = () => services.AddIdentityModule(Configuration(("PrismRag:Identity:DataProtection:KeyEncryption", "Key"), ("PrismRag:Identity:DataProtection:Key", key)), new TestEnvironment("Production"));

        act.Should().Throw<InvalidOperationException>().WithMessage(message);
    }

    [Fact]
    public void Development__without_a_key_encryption_key__keeps_the_ring_in_the_database_unencrypted()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIdentityModule(Configuration(), new TestEnvironment("Development"));
        using var provider = services.BuildServiceProvider();

        var management = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>>().Value;

        management.XmlRepository.Should().BeOfType<PrismRag.Infrastructure.Security.DatabaseXmlRepository>();
        management.XmlEncryptor.Should().BeNull();
    }

    [Fact]
    public void Host__without_a_database__keeps_the_framework_default()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIdentityModule(new ConfigurationBuilder().Build(), new TestEnvironment("Production"));
        using var provider = services.BuildServiceProvider();

        var management = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>>().Value;

        management.XmlRepository.Should().BeNull();
    }

    private static IConfiguration Configuration(params (string Key, string? Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection([new("ConnectionStrings:prismrag", NeverOpened), .. settings.Select(setting => new KeyValuePair<string, string?>(setting.Key, setting.Value))])
            .Build();
}
