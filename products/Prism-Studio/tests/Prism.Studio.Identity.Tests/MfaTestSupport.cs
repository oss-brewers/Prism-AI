using System.Formats.Cbor;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Security;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace Prism.Studio.Identity.Tests;

/// <summary>A signed-in test user: the browser with the session, and the account.</summary>
internal sealed record TestAccount(BrowserClient Browser, UserId Id, string Email);

/// <summary>
/// The identity module's routes on a test server over a migrated database, as the API host maps them, with a secret
/// store in memory, for the second factors and provisioning (WP-10.1). Registration is open, and no email is sent.
/// </summary>
internal sealed class IdentityApiHost : IAsyncDisposable
{
    public const string Password = "a long enough passphrase";

    /// <summary>The origin the test browser says its pages come from, which the passkey checks compare.</summary>
    public const string Origin = "https://localhost";

    private readonly HashSet<Guid> _delivered = [];

    private IdentityApiHost(WebApplication app, string baseAddress)
    {
        App = app;
        BaseAddress = baseAddress;
    }

    public WebApplication App { get; }

    /// <summary>The address the test browser calls: <see cref="Origin"/>, or <c>http://localhost</c> where plain HTTP is allowed.</summary>
    public string BaseAddress { get; }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Starts the host; with <paramref name="allowPlainHttp"/> it takes credentials over plain HTTP, as the opt-in lets it.</summary>
    public static async Task<IdentityApiHost> StartAsync(PostgresFixture server, bool allowPlainHttp = false)
    {
        var database = await IdentityHarness.MigratedDatabaseAsync(server);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:prismrag"] = database,
            ["Prism:Rag:Identity:Registration"] = "Open",
            [RequestProtection.AllowPlainHttpSetting] = allowPlainHttp ? bool.TrueString : null,
        });
        builder.Services.AddProblemDetails();
        builder.Services.AddPrismRagTenancy();
        builder.Services.AddPrismRagPersistence(builder.Configuration, checkSchemaVersion: false);
        builder.Services.AddIdentityModule(builder.Configuration, builder.Environment);
        builder.Services.Replace(ServiceDescriptor.Singleton<IEmailSender>(new RecordingEmailSender(configured: false)));
        builder.Services.AddSingleton<ISecretStore>(new InMemorySecretStore());
        var app = builder.Build();
        app.UseAuthentication();
        app.UseMiddleware<WorkspaceResolutionMiddleware>();
        app.UseAuthorization();
        app.MapIdentityEndpoints();
        await app.StartAsync(Cancellation);
        return new IdentityApiHost(app, allowPlainHttp ? "http://localhost" : Origin);
    }

    /// <summary>A browser of the platform's origin, with an anti-forgery token.</summary>
    public async Task<BrowserClient> BrowserAsync()
    {
        var client = App.GetTestClient();
        client.BaseAddress = new Uri(BaseAddress);
        var browser = new BrowserClient(client);
        browser.Headers["Origin"] = BaseAddress;
        await browser.RefreshAntiforgeryAsync();
        return browser;
    }

    /// <summary>A client without cookies or an anti-forgery token, for bearer tokens.</summary>
    public HttpClient Client()
    {
        var client = App.GetTestClient();
        client.BaseAddress = new Uri(BaseAddress);
        return client;
    }

    /// <summary>Registers an account and signs it in through the routes.</summary>
    public async Task<TestAccount> SignUpAsync(string name)
    {
        var email = $"user-{IdFactory.System.NewGuid():N}@example.com";
        var registered = await SendAsync(new RegisterUserCommand(email, Password, name));

        // The registration event gives the user a personal workspace, which a request without a workspace acts in.
        await EventDelivery.DeliverAsync(App.Services, TimeProvider.System, _delivered);
        var browser = await BrowserAsync();
        (await browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest(email, Password))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await browser.RefreshAntiforgeryAsync();
        return new TestAccount(browser, registered.Value.Created!.Value, email);
    }

    /// <summary>Signs the account in again in a new browser, with its password only.</summary>
    public async Task<(BrowserClient Browser, HttpResponseMessage Answer)> SignInAsync(string email)
    {
        var browser = await BrowserAsync();
        var answer = await browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest(email, Password));
        return (browser, answer);
    }

    /// <summary>Sets up an authenticator app through the routes; returns its secret and the recovery codes.</summary>
    public static async Task<(byte[] Secret, IReadOnlyList<string> RecoveryCodes)> EnrolTotpAsync(BrowserClient browser)
    {
        var begun = await ReadAsync<TotpEnrolmentResponse>(await browser.PostAsync("/api/v1/me/mfa/totp", null));
        var secret = OtpBase32.Decode(begun.Secret)!;
        var confirmed = await browser.PostAsync("/api/v1/me/mfa/totp/confirm", new ConfirmTotpRequest(CodeNow(secret)));
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync(Cancellation));
        await browser.RefreshAntiforgeryAsync();
        return (secret, (await ReadAsync<MfaEnrolmentResponse>(confirmed)).RecoveryCodes ?? []);
    }

    /// <summary>The app's code now.</summary>
    public static string CodeNow(byte[] secret) => Totp.Code(secret, Totp.StepAt(TimeProvider.System.GetUtcNow()));

    /// <summary>
    /// A code not used yet: the next step's, which the window accepts, so that a code given just after another in the
    /// same 30 seconds is not refused as used.
    /// </summary>
    public static string NextCode(byte[] secret, int ahead = 1) => Totp.Code(secret, Totp.StepAt(TimeProvider.System.GetUtcNow()) + ahead);

    public async Task<PrismRag.SharedKernel.Result<T>> SendAsync<T>(ICommand<T> command)
    {
        await using var scope = App.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(command, Cancellation);
    }

    public async Task<T> WithContextAsync<T>(Func<Infrastructure.IdentityDbContext, Task<T>> work)
    {
        await using var scope = App.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<Infrastructure.IdentityDbContext>());
    }

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        response.IsSuccessStatusCode.Should().BeTrue($"{(int)response.StatusCode}: {text}");
        return JsonSerializer.Deserialize<T>(text, JsonSerializerOptions.Web)!;
    }

    public static async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        if (text.Length == 0)
        {
            return null;
        }

        using var document = JsonDocument.Parse(text);
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    public async ValueTask DisposeAsync()
    {
        var database = App.Configuration.GetConnectionString(PersistenceOptions.ConnectionStringName);
        await App.DisposeAsync();
        using var connection = new Npgsql.NpgsqlConnection(database);
        Npgsql.NpgsqlConnection.ClearPool(connection);
    }
}

/// <summary>
/// A software authenticator for WebAuthn (level 3): an ECDSA P-256 key pair per credential, which answers the options
/// of a registration with a <c>none</c> attestation and those of an assertion with a signature, as a browser's
/// <c>PublicKeyCredential.toJSON()</c> would carry them. The relying party's id and the origin are the test server's.
/// </summary>
internal sealed class SoftwareAuthenticator : IDisposable
{
    private readonly Dictionary<string, (ECDsa Key, byte[] UserHandle)> _credentials = new(StringComparer.Ordinal);

    /// <summary>The signature counter the next assertion reports; a test sets it lower to act as a cloned authenticator.</summary>
    public uint SignCount { get; set; } = 1;

    /// <summary>The origin the client data names; a test changes it to act as another site.</summary>
    public string Origin { get; set; } = IdentityApiHost.Origin;

    /// <summary>The relying party the authenticator data is for.</summary>
    public string RelyingParty { get; set; } = "localhost";

    /// <summary>Makes a credential for the creation options; the answer is the credential's JSON.</summary>
    public JsonObject Register(JsonElement options)
    {
        var challenge = options.GetProperty("challenge").GetString()!;
        var userHandle = FromBase64Url(options.GetProperty("user").GetProperty("id").GetString()!);
        var credentialId = RandomNumberGenerator.GetBytes(32);
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var id = ToBase64Url(credentialId);
        _credentials[id] = (key, userHandle);

        var parameters = key.ExportParameters(includePrivateParameters: false);
        var cose = new CborWriter(CborConformanceMode.Ctap2Canonical);
        cose.WriteStartMap(5);
        cose.WriteInt32(1);
        cose.WriteInt32(2);
        cose.WriteInt32(3);
        cose.WriteInt32(-7);
        cose.WriteInt32(-1);
        cose.WriteInt32(1);
        cose.WriteInt32(-2);
        cose.WriteByteString(parameters.Q.X!);
        cose.WriteInt32(-3);
        cose.WriteByteString(parameters.Q.Y!);
        cose.WriteEndMap();

        // Authenticator data: the relying party's hash, user present and verified with attested credential data, a zero
        // counter, an AAGUID of zeros, then the credential's id and its public key.
        var authenticatorData = new List<byte>();
        authenticatorData.AddRange(SHA256.HashData(Encoding.UTF8.GetBytes(RelyingParty)));
        authenticatorData.Add(0x01 | 0x04 | 0x40);
        authenticatorData.AddRange(new byte[4]);
        authenticatorData.AddRange(new byte[16]);
        authenticatorData.Add((byte)(credentialId.Length >> 8));
        authenticatorData.Add((byte)credentialId.Length);
        authenticatorData.AddRange(credentialId);
        authenticatorData.AddRange(cose.Encode());

        var attestation = new CborWriter();
        attestation.WriteStartMap(3);
        attestation.WriteTextString("fmt");
        attestation.WriteTextString("none");
        attestation.WriteTextString("attStmt");
        attestation.WriteStartMap(0);
        attestation.WriteEndMap();
        attestation.WriteTextString("authData");
        attestation.WriteByteString([.. authenticatorData]);
        attestation.WriteEndMap();

        var clientData = ClientData("webauthn.create", challenge);
        return new JsonObject
        {
            ["id"] = id,
            ["rawId"] = id,
            ["type"] = "public-key",
            ["authenticatorAttachment"] = "platform",
            ["clientExtensionResults"] = new JsonObject(),
            ["response"] = new JsonObject
            {
                ["clientDataJSON"] = ToBase64Url(clientData),
                ["attestationObject"] = ToBase64Url(attestation.Encode()),
                ["transports"] = new JsonArray("internal"),
            },
        };
    }

    /// <summary>Signs the request options' challenge with the first credential they allow that this authenticator holds.</summary>
    public JsonObject Assert(JsonElement options)
    {
        var challenge = options.GetProperty("challenge").GetString()!;
        var allowed = options.TryGetProperty("allowCredentials", out var list) ? list.EnumerateArray().Select(entry => entry.GetProperty("id").GetString()!).ToList() : [];
        var id = allowed.Count > 0 ? allowed.First(_credentials.ContainsKey) : _credentials.Keys.First();
        var (key, userHandle) = _credentials[id];

        var authenticatorData = new List<byte>();
        authenticatorData.AddRange(SHA256.HashData(Encoding.UTF8.GetBytes(RelyingParty)));
        authenticatorData.Add(0x01 | 0x04);
        authenticatorData.Add((byte)(SignCount >> 24));
        authenticatorData.Add((byte)(SignCount >> 16));
        authenticatorData.Add((byte)(SignCount >> 8));
        authenticatorData.Add((byte)SignCount);
        var data = authenticatorData.ToArray();
        var clientData = ClientData("webauthn.get", challenge);
        var signature = key.SignData([.. data, .. SHA256.HashData(clientData)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        SignCount++;
        return new JsonObject
        {
            ["id"] = id,
            ["rawId"] = id,
            ["type"] = "public-key",
            ["authenticatorAttachment"] = "platform",
            ["clientExtensionResults"] = new JsonObject(),
            ["response"] = new JsonObject
            {
                ["clientDataJSON"] = ToBase64Url(clientData),
                ["authenticatorData"] = ToBase64Url(data),
                ["signature"] = ToBase64Url(signature),
                ["userHandle"] = ToBase64Url(userHandle),
            },
        };
    }

    public void Dispose()
    {
        foreach (var (key, _) in _credentials.Values)
        {
            key.Dispose();
        }
    }

    private byte[] ClientData(string type, string challenge) =>
        JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object> { ["type"] = type, ["challenge"] = challenge, ["origin"] = Origin, ["crossOrigin"] = false });

    private static string ToBase64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string text)
    {
        var padded = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '='));
    }
}

/// <summary>JSON bodies for the SCIM endpoints, which take <c>application/scim+json</c>.</summary>
internal static class ScimRequests
{
    public static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string? token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, $"/api/v1/scim/v2{path}");
        if (token is not null)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body is string text ? text : JsonSerializer.Serialize(body), Encoding.UTF8, "application/scim+json");
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static async Task<JsonObject> ReadAsync(HttpResponseMessage response) =>
        (JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)) as JsonObject)!;
}
