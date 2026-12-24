using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Errors;
using PrismRag.Plugins.Secrets.Vault;

namespace PrismRag.Plugins.Secrets.Tests;

/// <summary>
/// Vault's HTTP interface as the store calls it, against a scripted handler instead of a server: the transit key made
/// once on first use, answers without what was asked for refused, a missing entry read as none, the namespace and the
/// token file sent, a call that takes too long or cannot connect, and the health of a sealed or uninitialised Vault.
/// </summary>
[Trait("Category", "Unit")]
public sealed class VaultClientTests : IAsyncDisposable
{
    private const string Keys = "/v1/transit/keys/prismrag-secrets";

    private readonly Scripted _vault = new();
    private ServiceProvider? _provider;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }

        _vault.Dispose();
    }

    [Fact]
    public async Task Generate__makes_the_transit_key_once_when_it_is_missing__and_refuses_an_answer_without_a_key()
    {
        _vault.Answer("GET " + Keys, HttpStatusCode.NotFound, string.Empty);
        _vault.Answer("POST " + Keys, HttpStatusCode.NoContent, string.Empty);
        _vault.Answer("POST /v1/transit/datakey/plaintext/prismrag-secrets", HttpStatusCode.OK, """{ "data": { "plaintext": "AAECAw==", "ciphertext": "vault:v1:abc" } }""");
        var client = Client();

        var first = await client.GenerateAsync("context", Cancellation);
        _vault.Answer("POST /v1/transit/datakey/plaintext/prismrag-secrets", HttpStatusCode.OK, """{ "request_id": "1" }""");
        var empty = () => client.GenerateAsync("context", Cancellation);

        first.Plaintext.Should().Equal(0, 1, 2, 3);
        first.Wrapped.Should().Be("vault:v1:abc");
        (await empty.Should().ThrowAsync<PermanentPortException>()).WithMessage("Vault made no data key.");
        _vault.Calls.Count(call => call == "GET " + Keys).Should().Be(1, "the key is looked for once");
        _vault.Calls.Count(call => call == "POST " + Keys).Should().Be(1);
    }

    [Fact]
    public async Task Unwrap_and_rewrap__refuse_an_answer_without_the_key__an_empty_one_included()
    {
        _vault.Answer("POST /v1/transit/decrypt/prismrag-secrets", HttpStatusCode.OK, string.Empty);
        _vault.Answer("POST /v1/transit/rewrap/prismrag-secrets", HttpStatusCode.OK, """{ "data": {} }""");
        var client = Client();

        var unwrap = () => client.UnwrapAsync("vault:v1:abc", "context", Cancellation);
        var rewrap = () => client.RewrapAsync("vault:v1:abc", "context", Cancellation);

        (await unwrap.Should().ThrowAsync<PermanentPortException>()).WithMessage("Vault did not unwrap the data key.");
        (await rewrap.Should().ThrowAsync<PermanentPortException>()).WithMessage("Vault did not wrap the data key again.");
    }

    [Fact]
    public async Task Entries__a_missing_one_is_none__a_listing_keeps_the_prefix_s_names__and_a_deletion_of_none_passes()
    {
        _vault.Answer("GET /v1/secret/data/prismrag/missing", HttpStatusCode.NotFound, """{ "errors": [] }""");
        _vault.Answer("GET /v1/secret/data/prismrag/empty", HttpStatusCode.OK, """{ "data": {} }""");
        _vault.Answer("GET /v1/secret/data/prismrag/kept", HttpStatusCode.OK, """{ "data": { "data": { "entry": "value" } } }""");
        _vault.Answer("GET /v1/secret/metadata/prismrag/", HttpStatusCode.OK, """{ "data": { "keys": ["ws-1.a", null, "ws-2.b", "ws-1.c"] } }""");
        _vault.Answer("DELETE /v1/secret/metadata/prismrag/gone", HttpStatusCode.NotFound, string.Empty);
        var client = Client();

        var missing = await client.GetAsync("missing", Cancellation);
        var empty = await client.GetAsync("empty", Cancellation);
        var kept = await client.GetAsync("kept", Cancellation);
        var listed = await client.ListAsync("ws-1.", Cancellation).ToListAsync(Cancellation);
        await client.DeleteAsync("gone", Cancellation);

        missing.Should().BeNull();
        empty.Should().BeNull();
        kept.Should().Be("value");
        listed.Should().Equal("ws-1.a", "ws-1.c");
    }

    [Fact]
    public async Task Listing__of_a_folder_that_does_not_exist__is_empty()
    {
        _vault.Answer("GET /v1/secret/metadata/prismrag/", HttpStatusCode.NotFound, string.Empty);

        (await Client().ListAsync(string.Empty, Cancellation).ToListAsync(Cancellation)).Should().BeEmpty();
    }

    [Fact]
    public async Task Requests__carry_the_namespace__and_the_token_read_from_its_file()
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "  unit-test-token-from-file \n", Cancellation);
            _vault.Answer("GET /v1/secret/data/prismrag/kept", HttpStatusCode.OK, """{ "data": { "data": { "entry": "value" } } }""");
            var client = Client(options =>
            {
                options.Token = null;
                options.TokenFile = file;
                options.Namespace = "team-a";
            });

            await client.GetAsync("kept", Cancellation);

            _vault.Headers.Should().ContainSingle().Which.Should().Be(("unit-test-token-from-file", "team-a"));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task A_refusal__quotes_at_most_three_hundred_characters_of_what_Vault_said()
    {
        _vault.Answer("POST /v1/transit/decrypt/prismrag-secrets", HttpStatusCode.BadRequest, new string('e', 400));

        var failure = await FluentActions.Awaiting(() => Client().UnwrapAsync("vault:v1:abc", "context", Cancellation)).Should().ThrowAsync<PermanentPortException>();

        failure.Which.Message.Should().Be($"Vault refused the call (400): {new string('e', 300)}");
    }

    [Fact]
    public async Task A_call_that_takes_too_long__times_out__and_one_that_cannot_connect__is_transient()
    {
        _vault.Hang("GET /v1/secret/data/prismrag/slow");
        _vault.Fail("GET /v1/secret/data/prismrag/down", new HttpRequestException("Connection refused."));
        var client = Client(options => options.Timeout = TimeSpan.FromMilliseconds(200));

        var slow = () => client.GetAsync("slow", Cancellation);
        var down = () => client.GetAsync("down", Cancellation);

        await slow.Should().ThrowAsync<TimeoutPortException>();
        (await down.Should().ThrowAsync<TransientPortException>()).Which.Message.Should().Contain("Connection refused.");
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, true, "active")]
    [InlineData(HttpStatusCode.ServiceUnavailable, false, "sealed")]
    [InlineData(HttpStatusCode.NotImplemented, false, "not initialised")]
    [InlineData((HttpStatusCode)473, true, "status 473")]
    public async Task Health__says_what_Vault_answered(HttpStatusCode status, bool healthy, string said)
    {
        _vault.Answer("GET /v1/sys/health", status, "{}");

        (await Client().HealthAsync(Cancellation)).Should().Be((healthy, said));
    }

    [Fact]
    public async Task Health_check__reports_a_sealed_Vault_with_the_registration_s_failure_status__and_an_unreachable_one()
    {
        _vault.Answer("GET /v1/sys/health", HttpStatusCode.ServiceUnavailable, "{}");
        var check = new VaultHealthCheck(Options(), Factory());
        var registration = new HealthCheckContext { Registration = new HealthCheckRegistration(VaultHealthCheck.Name, check, HealthStatus.Degraded, null) };

        var sealedDefault = await check.CheckHealthAsync(null!, Cancellation);
        var sealedDegraded = await check.CheckHealthAsync(registration, Cancellation);
        _vault.Fail("GET /v1/sys/health", new HttpRequestException("Connection refused."));
        var unreachable = await check.CheckHealthAsync(registration, Cancellation);
        _vault.Answer("GET /v1/sys/health", HttpStatusCode.OK, "{}");
        var active = await check.CheckHealthAsync(new HealthCheckContext(), Cancellation);

        sealedDefault.Should().BeEquivalentTo(new { Status = HealthStatus.Unhealthy, Description = "Vault is sealed." });
        sealedDegraded.Status.Should().Be(HealthStatus.Degraded);
        unreachable.Should().BeEquivalentTo(new { Status = HealthStatus.Degraded, Description = "Vault cannot be reached." });
        active.Should().BeEquivalentTo(new { Status = HealthStatus.Healthy, Description = "Vault is active." });
    }

    private static VaultSecretsOptions Options(Action<VaultSecretsOptions>? configure = null)
    {
        var options = new VaultSecretsOptions { Address = new Uri("http://vault.example.test:8200"), Token = "unit-test-token" };
        configure?.Invoke(options);
        return options;
    }

    private VaultClient Client(Action<VaultSecretsOptions>? configure = null) => new(Options(configure), Factory());

    private IHttpClientFactory Factory()
    {
        if (_provider is null)
        {
            var services = new ServiceCollection();
            services.AddHttpClient("PrismRag.Secrets.Vault", client => client.Timeout = Timeout.InfiniteTimeSpan).ConfigurePrimaryHttpMessageHandler(() => _vault);
            _provider = services.BuildServiceProvider();
        }

        return _provider.GetRequiredService<IHttpClientFactory>();
    }

    /// <summary>Answers each method and path as the test says; anything else is not found.</summary>
    private sealed class Scripted : HttpMessageHandler
    {
        private readonly Dictionary<string, Func<CancellationToken, Task<HttpResponseMessage>>> _answers = new(StringComparer.Ordinal);

        public List<string> Calls { get; } = [];

        public List<(string? Token, string? Namespace)> Headers { get; } = [];

        public void Answer(string call, HttpStatusCode status, string body) =>
            _answers[call] = _ => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });

        public void Hang(string call) => _answers[call] = async cancellationToken =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        };

        public void Fail(string call, Exception failure) => _answers[call] = _ => Task.FromException<HttpResponseMessage>(failure);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var call = $"{request.Method} {request.RequestUri!.AbsolutePath}";
            Calls.Add(call);
            if (request.Headers.TryGetValues("X-Vault-Token", out var tokens))
            {
                Headers.Add((tokens.Single(), request.Headers.TryGetValues("X-Vault-Namespace", out var spaces) ? spaces.Single() : null));
            }

            return _answers.TryGetValue(call, out var answer) ? answer(cancellationToken) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent(string.Empty) });
        }
    }
}
