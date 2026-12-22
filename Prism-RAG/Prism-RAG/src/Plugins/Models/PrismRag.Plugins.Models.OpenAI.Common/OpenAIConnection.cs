using System.ClientModel;
using System.ClientModel.Primitives;
using System.Globalization;
using System.Net.Http.Headers;
using OpenAI;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Security;

namespace PrismRag.Plugins.Models.OpenAI.Common;

/// <summary>
/// Makes the OpenAI SDK's client for a provider instance: its endpoint, its organisation and project, its timeout, and a
/// key read from the secret store on the first request, so that a synchronous factory never waits on the store. The
/// SDK's own retries are off: the platform's resilience pipeline retries, on the HTTP client of the instance that the
/// host's <see cref="IProviderHttpClientFactory"/> gives, with the guard against private addresses (WP-2.8). Without a
/// factory, as in a plugin's own tests, the SDK makes its own client.
/// </summary>
public sealed class OpenAIConnection(ISecretStore secrets, IProviderHttpClientFactory? httpClients = null)
{
    /// <summary>The setting of an instance's timeout, in seconds.</summary>
    public const string TimeoutSetting = "timeoutSeconds";

    /// <summary>The setting of an instance's organisation.</summary>
    public const string OrganisationSetting = "organisation";

    /// <summary>The setting of an instance's project.</summary>
    public const string ProjectSetting = "project";

    /// <summary>How long a request may take when the instance does not say.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(100);

    /// <summary>
    /// A client of the instance, at its endpoint or the given default. Without stream usage, a streamed request goes
    /// without <c>stream_options</c>, which some compatible servers refuse. The instance's key goes as a bearer token
    /// unless <paramref name="authentication"/> puts a credential on each request in another way.
    /// </summary>
    public OpenAIClient Client(ProviderInstance instance, Uri defaultEndpoint, bool streamUsage = true, PipelinePolicy? authentication = null)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(defaultEndpoint);
        return Client(instance, instance.Endpoint ?? defaultEndpoint, authentication ?? new SecretKeyPolicy(secrets, instance.Credential, "Authorization", "Bearer"), streamUsage);
    }

    /// <summary>A policy that puts the instance's key on each request in the header named, read from the secret store once.</summary>
    public PipelinePolicy KeyPolicy(SecretRef? credential, string header, string? scheme = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(header);
        return new SecretKeyPolicy(secrets, credential, header, scheme);
    }

    private OpenAIClient Client(ProviderInstance instance, Uri endpoint, PipelinePolicy authentication, bool streamUsage)
    {
        var options = new OpenAIClientOptions
        {
            Endpoint = endpoint,
            OrganizationId = Setting(instance, OrganisationSetting),
            ProjectId = Setting(instance, ProjectSetting),
            NetworkTimeout = TimeoutOf(instance),
            RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
        };
        if (httpClients is not null)
        {
            options.Transport = new HttpClientPipelineTransport(httpClients.CreateClient(instance));
        }

        options.AddPolicy(authentication, PipelinePosition.PerTry);
        if (!streamUsage)
        {
            options.AddPolicy(new StreamOptionsRemoval(), PipelinePosition.PerCall);
        }

        return new OpenAIClient(new ApiKeyCredential("set-per-request"), options);
    }

    /// <summary>The instance's timeout: its <c>timeoutSeconds</c> setting, or 100 seconds.</summary>
    public static TimeSpan TimeoutOf(ProviderInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return Setting(instance, TimeoutSetting) is { } text && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : DefaultTimeout;
    }

    private static string? Setting(ProviderInstance instance, string name) =>
        instance.Settings.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

    /// <summary>Takes <c>stream_options</c> out of a request's JSON body.</summary>
    private sealed class StreamOptionsRemoval : PipelinePolicy
    {
        public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex) =>
            ProcessAsync(message, pipeline, currentIndex).AsTask().GetAwaiter().GetResult();

        public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            ArgumentNullException.ThrowIfNull(message);
            if (message.Request.Content is { } content)
            {
                using var buffer = new MemoryStream();
                await content.WriteToAsync(buffer, message.CancellationToken).ConfigureAwait(false);
                if (System.Text.Json.Nodes.JsonNode.Parse(buffer.ToArray()) is System.Text.Json.Nodes.JsonObject body && body.Remove("stream_options"))
                {
                    message.Request.Content = BinaryContent.Create(BinaryData.FromString(body.ToJsonString()));
                }
            }

            await ProcessNextAsync(message, pipeline, currentIndex).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Puts the instance's key on each request, in the header named, read from the secret store once, as every reveal
    /// is audited. A request of an instance without a credential goes without one.
    /// </summary>
    private sealed class SecretKeyPolicy(ISecretStore secrets, SecretRef? credential, string header, string? scheme) : PipelinePolicy
    {
        private Task<string>? _key;

        public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex) =>
            ProcessAsync(message, pipeline, currentIndex).AsTask().GetAwaiter().GetResult();

        public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            ArgumentNullException.ThrowIfNull(message);
            message.Request.Headers.Remove("Authorization");
            if (credential is { } reference)
            {
                var key = await KeyAsync(reference, message.CancellationToken).ConfigureAwait(false);
                message.Request.Headers.Set(header, scheme is null ? key : new AuthenticationHeaderValue(scheme, key).ToString());
            }

            await ProcessNextAsync(message, pipeline, currentIndex).ConfigureAwait(false);
        }

        private async Task<string> KeyAsync(SecretRef reference, CancellationToken cancellationToken)
        {
            // One reveal serves every request of the client; a reveal that failed is tried again by the next request.
            var reveal = Volatile.Read(ref _key) ?? Interlocked.CompareExchange(ref _key, secrets.RevealAsync(reference, CancellationToken.None), null) ?? _key!;
            try
            {
                return await reveal.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _ = Interlocked.CompareExchange(ref _key, null, reveal);
                throw new PermanentPortException("The credential of the provider instance could not be read from the secret store.", exception);
            }
        }
    }
}
