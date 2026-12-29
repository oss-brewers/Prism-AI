using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Secrets.Envelope;
using PrismRag.Plugins.Secrets.Vault;

[assembly: PrismRagPlugin(typeof(SecretsVaultPlugin))]

namespace PrismRag.Plugins.Secrets.Vault;

/// <summary>The secret store on HashiCorp Vault or OpenBao, under the provider key <c>vault</c>.</summary>
public sealed class SecretsVaultPlugin() : PrismRagPluginBase(PluginId, "Vault secret store", PortId.SecretStore)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "secrets.vault";

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:SecretStore:Provider</c>.</summary>
    public const string ProviderKey = "vault";

    /// <summary>The name of the plugin's HTTP client.</summary>
    internal const string ClientName = "PrismRag.Secrets.Vault";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(VaultSecretsOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddHttpClient(ClientName, client => client.Timeout = Timeout.InfiniteTimeSpan).RemoveAllResilienceHandlers();
        builder
            .AddSecretStore<VaultSecretStore>(ProviderKey)
            .AddHealthCheck<VaultHealthCheck>(VaultHealthCheck.Name);
    }
}

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:secrets.vault</c> and
/// <c>Prism:Rag:Plugins:SecretStore:Options</c>.
/// </summary>
public sealed class VaultSecretsOptions : IValidatableObject
{
    /// <summary>The address of Vault, such as <c>https://vault.internal:8200</c>.</summary>
    [Required]
    public Uri Address { get; set; } = new("http://localhost:8200");

    /// <summary>The token the plugin calls Vault with. <see cref="TokenFile"/> is preferred: an agent keeps a file's token renewed.</summary>
    public string? Token { get; set; }

    /// <summary>A file that holds the token, read before every call, such as the sink of a Vault agent.</summary>
    public string? TokenFile { get; set; }

    /// <summary>The Vault namespace, for Vault Enterprise or OpenBao namespaces; empty for none.</summary>
    public string? Namespace { get; set; }

    /// <summary>Where the transit engine is mounted.</summary>
    [Required]
    public string TransitMount { get; set; } = "transit";

    /// <summary>The transit key that wraps the data keys. The plugin creates it when it is missing, if its policy allows.</summary>
    [Required]
    public string TransitKey { get; set; } = "prismrag-secrets";

    /// <summary>Where the KV version 2 engine that keeps the entries is mounted.</summary>
    [Required]
    public string KvMount { get; set; } = "secret";

    /// <summary>The folder of the KV engine the entries are kept in.</summary>
    [Required]
    public string KvPath { get; set; } = "prismrag";

    /// <summary>The longest a call to Vault may take.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(Token) && string.IsNullOrWhiteSpace(TokenFile))
        {
            yield return new ValidationResult("Vault needs a token: set TokenFile (preferred) or Token.", [nameof(TokenFile), nameof(Token)]);
        }
    }
}

/// <summary>The envelope store over Vault's transit and KV engines.</summary>
internal sealed class VaultSecretStore : EnvelopeSecretStore
{
    public VaultSecretStore(VaultSecretsOptions options, IHttpClientFactory clients, TimeProvider timeProvider, ILogger<VaultSecretStore> logger)
        : this(new VaultClient(options, clients), timeProvider, logger)
    {
    }

    private VaultSecretStore(VaultClient client, TimeProvider timeProvider, ILogger logger)
        : base(SecretsVaultPlugin.PluginId, SecretsVaultPlugin.ProviderKey, "prismrag", client, client, timeProvider, logger) => Client = client;

    /// <summary>The client of Vault the store calls.</summary>
    internal VaultClient Client { get; }
}

/// <summary>
/// Vault's HTTP interface: the transit engine makes, unwraps, rewraps and rotates the data keys (its key is created on
/// first use), and the KV version 2 engine keeps the entries, one secret per entry; a deletion removes every version.
/// </summary>
internal sealed class VaultClient(VaultSecretsOptions options, IHttpClientFactory clients) : IKeyService, ISecretVault
{
    private volatile bool _keyEnsured;

    private string Transit => $"v1/{options.TransitMount.Trim('/')}";

    private string Kv => $"v1/{options.KvMount.Trim('/')}";

    private string Folder => options.KvPath.Trim('/');

    /// <inheritdoc />
    public async Task<DataKey> GenerateAsync(string context, CancellationToken cancellationToken)
    {
        await EnsureKeyAsync(cancellationToken).ConfigureAwait(false);
        var answer = await SendAsync(HttpMethod.Post, $"{Transit}/datakey/plaintext/{Uri.EscapeDataString(options.TransitKey)}", new JsonObject { ["bits"] = 256 }, cancellationToken).ConfigureAwait(false);
        var data = answer?["data"] ?? throw new PermanentPortException("Vault made no data key.");
        return new DataKey(Convert.FromBase64String(data["plaintext"]!.GetValue<string>()), data["ciphertext"]!.GetValue<string>());
    }

    /// <inheritdoc />
    public async Task<byte[]> UnwrapAsync(string wrapped, string context, CancellationToken cancellationToken)
    {
        var answer = await SendAsync(HttpMethod.Post, $"{Transit}/decrypt/{Uri.EscapeDataString(options.TransitKey)}", new JsonObject { ["ciphertext"] = wrapped }, cancellationToken).ConfigureAwait(false);
        return Convert.FromBase64String(answer?["data"]?["plaintext"]?.GetValue<string>() ?? throw new PermanentPortException("Vault did not unwrap the data key."));
    }

    /// <inheritdoc />
    public async Task<string> RewrapAsync(string wrapped, string context, CancellationToken cancellationToken)
    {
        var answer = await SendAsync(HttpMethod.Post, $"{Transit}/rewrap/{Uri.EscapeDataString(options.TransitKey)}", new JsonObject { ["ciphertext"] = wrapped }, cancellationToken).ConfigureAwait(false);
        return answer?["data"]?["ciphertext"]?.GetValue<string>() ?? throw new PermanentPortException("Vault did not wrap the data key again.");
    }

    /// <inheritdoc />
    public async Task RotateAsync(CancellationToken cancellationToken)
    {
        await EnsureKeyAsync(cancellationToken).ConfigureAwait(false);
        await SendAsync(HttpMethod.Post, $"{Transit}/keys/{Uri.EscapeDataString(options.TransitKey)}/rotate", null, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task PutAsync(string name, string value, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, $"{Kv}/data/{Folder}/{Uri.EscapeDataString(name)}", new JsonObject { ["data"] = new JsonObject { ["entry"] = value } }, cancellationToken);

    /// <inheritdoc />
    public async Task<string?> GetAsync(string name, CancellationToken cancellationToken)
    {
        var answer = await SendAsync(HttpMethod.Get, $"{Kv}/data/{Folder}/{Uri.EscapeDataString(name)}", null, cancellationToken, missingIsNull: true).ConfigureAwait(false);
        return answer?["data"]?["data"]?["entry"]?.GetValue<string>();
    }

    /// <inheritdoc />
    public Task DeleteAsync(string name, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Delete, $"{Kv}/metadata/{Folder}/{Uri.EscapeDataString(name)}", null, cancellationToken, missingIsNull: true);

    /// <inheritdoc />
    public async IAsyncEnumerable<string> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var answer = await SendAsync(HttpMethod.Get, $"{Kv}/metadata/{Folder}/?list=true", null, cancellationToken, missingIsNull: true).ConfigureAwait(false);
        foreach (var key in answer?["data"]?["keys"]?.AsArray() ?? [])
        {
            if (key?.GetValue<string>() is { } name && name.StartsWith(prefix, StringComparison.Ordinal))
            {
                yield return name;
            }
        }
    }

    /// <summary>Whether Vault answers and is unsealed, with what it said.</summary>
    public async Task<(bool Healthy, string Status)> HealthAsync(CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(options.Timeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(options.Address, "v1/sys/health?standbyok=true&perfstandbyok=true"));
        using var response = await clients.CreateClient(SecretsVaultPlugin.ClientName).SendAsync(request, limit.Token).ConfigureAwait(false);
        return ((int)response.StatusCode is 200 or 429 or 473, response.StatusCode switch
        {
            HttpStatusCode.OK => "active",
            HttpStatusCode.ServiceUnavailable => "sealed",
            HttpStatusCode.NotImplemented => "not initialised",
            _ => $"status {(int)response.StatusCode}",
        });
    }

    private async Task EnsureKeyAsync(CancellationToken cancellationToken)
    {
        if (_keyEnsured)
        {
            return;
        }

        // Two callers may both create the key: Vault creates it once and leaves an existing key as it is.
        var key = $"{Transit}/keys/{Uri.EscapeDataString(options.TransitKey)}";
        if (await SendAsync(HttpMethod.Get, key, null, cancellationToken, missingIsNull: true).ConfigureAwait(false) is null)
        {
            await SendAsync(HttpMethod.Post, key, new JsonObject { ["type"] = "aes256-gcm96" }, cancellationToken).ConfigureAwait(false);
        }

        _keyEnsured = true;
    }

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken, bool missingIsNull = false)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(options.Timeout);
        using var request = new HttpRequestMessage(method, new Uri(options.Address, path));
        request.Headers.Add("X-Vault-Token", await TokenAsync(cancellationToken).ConfigureAwait(false));
        if (!string.IsNullOrWhiteSpace(options.Namespace))
        {
            request.Headers.Add("X-Vault-Namespace", options.Namespace);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        try
        {
            using var response = await clients.CreateClient(SecretsVaultPlugin.ClientName).SendAsync(request, limit.Token).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return text.Length == 0 ? null : JsonNode.Parse(text);
            }

            if (response.StatusCode == HttpStatusCode.NotFound && missingIsNull)
            {
                return null;
            }

            var message = $"Vault refused the call ({(int)response.StatusCode}): {(text.Length > 300 ? text[..300] : text)}";
            throw response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new AuthenticationPortException(message),
                HttpStatusCode.TooManyRequests => new ThrottledPortException(message),
                >= HttpStatusCode.InternalServerError => new TransientPortException(message),
                _ => new PermanentPortException(message),
            };
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutPortException($"Vault did not answer within {options.Timeout}.", exception);
        }
        catch (HttpRequestException exception)
        {
            throw new TransientPortException($"Vault cannot be reached: {exception.Message}", exception);
        }
    }

    private async Task<string> TokenAsync(CancellationToken cancellationToken) =>
        !string.IsNullOrWhiteSpace(options.TokenFile)
            ? (await File.ReadAllTextAsync(options.TokenFile, cancellationToken).ConfigureAwait(false)).Trim()
            : options.Token ?? string.Empty;
}

/// <summary>Healthy while Vault answers and is unsealed.</summary>
internal sealed class VaultHealthCheck(VaultSecretsOptions options, IHttpClientFactory clients) : IHealthCheck
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "secrets.vault";

    private readonly VaultClient _client = new(options, clients);

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var (healthy, status) = await _client.HealthAsync(cancellationToken).ConfigureAwait(false);
            return healthy
                ? HealthCheckResult.Healthy($"Vault is {status}.")
                : new HealthCheckResult(context?.Registration?.FailureStatus ?? HealthStatus.Unhealthy, $"Vault is {status}.");
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new HealthCheckResult(context?.Registration?.FailureStatus ?? HealthStatus.Unhealthy, "Vault cannot be reached.", exception);
        }
    }
}
