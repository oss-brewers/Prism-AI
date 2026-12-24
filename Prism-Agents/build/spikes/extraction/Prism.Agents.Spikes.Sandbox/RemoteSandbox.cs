using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Prism.Agents.Sandbox;

// Lifted from Prism-RAG src/Plugins/Sandbox/PrismRag.Plugins.Sandbox.Remote/RemoteSandbox.cs. What changed, and why, is marked "Spike:".
// Spike: the port exceptions are WP-0.3's; RemoteSandboxPlugin (PrismRagPluginBase, the plugin registry) is replaced by
// SandboxRegistration.AddRemoteSandbox on PrismAgentsBuilder.
namespace Prism.Agents.Spikes.Sandbox;

/// <summary>The deployment's defaults of the remote sandbox; an administrator's settings override them.</summary>
public sealed class RemoteSandboxOptions
{
    /// <summary>The executor's address; <c>POST {address}/execute</c> runs code.</summary>
    public Uri? Url { get; set; }

    /// <summary>The bearer token the executor expects, if any.</summary>
    public string? Token { get; set; }

    /// <summary>How long a run may take unless its request says less.</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>The languages the executor runs.</summary>
    public IList<string> Languages { get; } = ["python", "javascript"];
}

/// <summary>
/// The remote sandbox protocol: <c>POST {url}/execute</c> with the language, the code, the inputs (by name, as JSON),
/// the files (base64), the time and memory limits and whether the network is allowed, and the answer is the exit status,
/// the output, the returned value, the files left, the duration and whether the time ran out. <c>GET {url}/health</c>
/// answers 200 when the executor can run code. An answer of 400 is a request the executor refuses, such as a language
/// it does not run.
/// </summary>
public sealed class RemoteSandbox(IHttpClientFactory clients, RemoteSandboxOptions options) : ICodeSandbox
{
    /// <summary>The name of the HTTP client.</summary>
    public const string ClientName = "sandbox.remote";

    /// <summary>The key that selects the provider.</summary>
    // Spike: was RemoteSandboxPlugin.ProviderKey.
    public const string ProviderKey = "remote";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <inheritdoc />
    public SandboxDescriptor Descriptor { get; } = new()
    {
        Id = ProviderKey, // Spike: the key was RemoteSandboxPlugin.ProviderKey.
        DisplayName = "Remote sandbox",
        Languages = [.. options.Languages],
        Capabilities = SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput,
        MaximumTimeout = TimeSpan.FromMinutes(10),
        // Spike: the settings schema of Prism-RAG's admin console is left behind; the options are .NET options (RemoteSandboxOptions).
    };

    /// <inheritdoc />
    public async Task<SandboxResult> ExecuteAsync(SandboxRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Descriptor.Languages.Contains(request.Language, StringComparer.OrdinalIgnoreCase))
        {
            throw new PermanentPortException($"The remote sandbox runs {string.Join(" and ", Descriptor.Languages)}, not {request.Language}.");
        }

        var (url, token, timeoutSeconds) = Settings(); // Spike: no administrator's settings over the options (request.Settings is left behind).
        var timeout = TimeSpan.FromSeconds(Math.Min(request.Timeout?.TotalSeconds ?? timeoutSeconds, Descriptor.MaximumTimeout.TotalSeconds));
        var body = new RemoteExecuteRequest(
            request.Language,
            request.Code,
            request.Inputs.ToDictionary(input => input.Key, input => Parse(input.Value), StringComparer.Ordinal),
            [.. request.Files.Select(file => new RemoteSandboxFile(file.Name, Convert.ToBase64String(file.Content.Span)))],
            (long)timeout.TotalMilliseconds,
            request.MemoryLimitBytes,
            request.AllowNetwork);

        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(url, "execute")) { Content = JsonContent.Create(body, options: _json) };
        Authorize(message, token);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout + TimeSpan.FromSeconds(30));
        var clock = Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            response = await clients.CreateClient(ClientName).SendAsync(message, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutPortException($"The remote sandbox at {url.Host} did not answer within {(timeout + TimeSpan.FromSeconds(30)).TotalSeconds.ToString(CultureInfo.InvariantCulture)} s.");
        }
        catch (HttpRequestException failure)
        {
            throw new TransientPortException($"The remote sandbox at {url.Host} could not be reached: {failure.Message}", failure);
        }

        using (response)
        {
            await EnsureAsync(response, url, limit.Token).ConfigureAwait(false);
            var answer = await response.Content.ReadFromJsonAsync<RemoteExecuteResponse>(_json, limit.Token).ConfigureAwait(false)
                ?? throw new PermanentPortException($"The remote sandbox at {url.Host} answered nothing.");
            return new SandboxResult(answer.ExitCode, answer.Stdout ?? string.Empty, answer.Stderr ?? string.Empty)
            {
                Result = answer.Result is { } result ? result.ToJsonString() : null,
                Files = [.. (answer.Files ?? []).Select(file => new SandboxFile(file.Name, Convert.FromBase64String(file.Content)))],
                Duration = answer.DurationMs is { } milliseconds ? TimeSpan.FromMilliseconds(milliseconds) : clock.Elapsed,
                TimedOut = answer.TimedOut,
            };
        }
    }

    /// <inheritdoc />
    // Spike: HealthReport became SandboxHealth (WP-6.1).
    public async Task<SandboxHealth> CheckHealthAsync(CancellationToken cancellationToken)
    {
        if (options.Url is null)
        {
            return new SandboxHealth(false, "No executor address is configured.");
        }

        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(Root(options.Url), "health"));
            Authorize(message, options.Token);
            using var response = await clients.CreateClient(ClientName).SendAsync(message, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? SandboxHealth.Ok
                : new SandboxHealth(false, $"The executor answered {((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)}.");
        }
        catch (HttpRequestException failure)
        {
            return new SandboxHealth(false, $"The executor could not be reached: {failure.Message}");
        }
    }

    // Spike: Prism-RAG laid an administrator's saved settings (the address, the token, the time limit; from its settings service and secret
    // store) over the options; the options alone are used here.
    private (Uri Url, string? Token, int TimeoutSeconds) Settings()
    {
        var url = options.Url;
        if (url is null || url.Scheme is not ("http" or "https"))
        {
            throw new PermanentPortException("The remote sandbox has no executor address: an administrator sets it under Administration, Sandbox.");
        }

        return (Root(url), options.Token, options.TimeoutSeconds);
    }

    // The address with a final slash, so that the protocol's paths are relative to it.
    private static Uri Root(Uri url) => url.AbsoluteUri.EndsWith('/') ? url : new Uri(url.AbsoluteUri + "/");

    private static void Authorize(HttpRequestMessage message, string? token)
    {
        if (!string.IsNullOrEmpty(token))
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }

    private static async Task EnsureAsync(HttpResponseMessage response, Uri url, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var detail = text.Length > 500 ? text[..500] : text;
        var status = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
        throw response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity
            ? new PermanentPortException($"The remote sandbox at {url.Host} refused the run ({status}): {detail}")
            : new TransientPortException($"The remote sandbox at {url.Host} failed ({status}): {detail}");
    }

    private static JsonNode? Parse(string value)
    {
        try
        {
            return JsonNode.Parse(value);
        }
        catch (JsonException)
        {
            return JsonValue.Create(value);
        }
    }
}

/// <summary>A file on the wire: its name and its bytes in base64.</summary>
/// <param name="Name">The file's name.</param>
/// <param name="Content">Its bytes, base64.</param>
public sealed record RemoteSandboxFile(string Name, string Content);

/// <summary>The body of <c>POST /execute</c>.</summary>
/// <param name="Language">The language.</param>
/// <param name="Code">The code.</param>
/// <param name="Inputs">The inputs by name.</param>
/// <param name="Files">The files to place where the code reads them.</param>
/// <param name="TimeoutMs">The time limit.</param>
/// <param name="MemoryBytes">The memory limit, or null for the executor's.</param>
/// <param name="AllowNetwork">Whether the code may reach the network, where the executor allows it.</param>
public sealed record RemoteExecuteRequest(string Language, string Code, IReadOnlyDictionary<string, JsonNode?> Inputs, IReadOnlyList<RemoteSandboxFile> Files, long TimeoutMs, long? MemoryBytes, bool AllowNetwork);

/// <summary>The answer of <c>POST /execute</c>.</summary>
/// <param name="ExitCode">The exit status.</param>
/// <param name="Stdout">Standard output.</param>
/// <param name="Stderr">Standard error.</param>
/// <param name="Result">The value the code returned.</param>
/// <param name="Files">The files it left.</param>
/// <param name="DurationMs">How long it ran.</param>
/// <param name="TimedOut">Whether it was stopped at its time limit.</param>
public sealed record RemoteExecuteResponse(int ExitCode, string? Stdout, string? Stderr, JsonNode? Result, IReadOnlyList<RemoteSandboxFile>? Files, double? DurationMs, bool TimedOut);
