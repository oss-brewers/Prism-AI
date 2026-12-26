using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Plugins.Parsing.Text;

namespace PrismRag.Plugins.Parsing.Docling;

/// <summary>The settings of <c>parsing.docling</c>, read from <c>Prism:Rag:Plugins:Catalogue:parsing.docling</c>.</summary>
public sealed class RemoteParserOptions
{
    /// <summary>The protocol of <see cref="RemoteParser"/>'s own remote parser services.</summary>
    public const string PrismRagProtocol = "prismrag";

    /// <summary>The protocol of the open-source docling-serve service.</summary>
    public const string DoclingServeProtocol = "docling-serve";

    /// <summary>The address of the service; the parser is unavailable without one.</summary>
    public Uri? Endpoint { get; set; }

    /// <summary>The protocol it speaks: <c>prismrag</c> or <c>docling-serve</c>.</summary>
    [Required]
    public string Protocol { get; set; } = DoclingServeProtocol;

    /// <summary>A key sent as <c>Authorization: Bearer</c>, when the service asks for one.</summary>
    public string? ApiKey { get; set; }

    /// <summary>The formats sent to the service.</summary>
    public IList<string> Formats { get; } = ["pdf", "docx", "pptx", "xlsx", "html", "png", "jpg", "jpeg", "tiff"];

    /// <summary>How long to wait between two polls.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a parse may take.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "02:00:00")]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// A parsing service over HTTP (design document 05, section 6.1; FR-PARSE-013), of one of two protocols. The remote parser
/// protocol: <c>POST {endpoint}/parse</c> with the file and its options as <c>multipart/form-data</c> answers a job id;
/// <c>GET {endpoint}/jobs/{id}</c> answers its status (<c>queued</c>, <c>running</c>, <c>succeeded</c>, <c>failed</c>) and,
/// once it succeeded, the parsed document as the common model's JSON. The docling-serve adapter submits to
/// <c>/v1/convert/file/async</c>, polls <c>/v1/status/poll/{task}</c>, reads the Markdown of <c>/v1/result/{task}</c> and maps
/// it to blocks as the Markdown parser does. A service that fails (5xx) or cannot be reached is transient, one that refuses
/// the file (4xx) or fails the job permanent, and one that takes longer than <c>Timeout</c> a timeout.
/// </summary>
/// <param name="clients">The HTTP clients; the client <see cref="ClientName"/> is used.</param>
/// <param name="options">The settings.</param>
/// <param name="time">The clock the polls wait on.</param>
public sealed class RemoteParser(IHttpClientFactory clients, RemoteParserOptions options, TimeProvider time) : IDocumentParser, IParserAvailability
{
    /// <summary>The name of the HTTP client.</summary>
    public const string ClientName = "parsing.docling";

    /// <summary>The largest file sent.</summary>
    public const long MaximumBytes = 256L * 1024 * 1024;

    private const string Stage = "parse";

    /// <inheritdoc />
    public ParserDescriptor Descriptor { get; } = new()
    {
        Id = "docling.remote",
        DisplayName = "Remote parsing service",
        Version = "1.0",
        Formats = [.. options.Formats.Select(format => string.Concat(format.Select(char.ToLowerInvariant)))],
        Isolation = IsolationMode.Remote,
    };

    /// <inheritdoc />
    public ParserAvailability Availability => options.Endpoint is null
        ? new ParserAvailability(false, "Its service is not configured: set Endpoint in the settings of the plugin.")
        : ParserAvailability.Available;

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options)
    {
        ArgumentNullException.ThrowIfNull(file);
        return Availability.IsAvailable && Descriptor.Formats.Contains(file.Extension, StringComparer.OrdinalIgnoreCase) && file.Length <= MaximumBytes;
    }

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        cancellationToken.ThrowIfCancellationRequested();
        var endpoint = options.Endpoint ?? throw new PermanentPortException("The remote parsing service has no endpoint configured.");
        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            await request.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            bytes = buffer.ToArray();
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(options.Timeout);
        var client = clients.CreateClient(ClientName);
        var docling = string.Equals(options.Protocol, RemoteParserOptions.DoclingServeProtocol, StringComparison.OrdinalIgnoreCase);
        try
        {
            var job = await SubmitAsync(client, endpoint, docling, bytes, request, limit.Token, cancellationToken).ConfigureAwait(false);
            progress.Report(new StageProgress(Stage, 0.1, "Submitted"));
            var parsed = docling
                ? await DoclingResultAsync(client, endpoint, job, request, limit.Token, cancellationToken).ConfigureAwait(false)
                : await PrismRagResultAsync(client, endpoint, job, limit.Token, cancellationToken).ConfigureAwait(false);
            progress.Report(new StageProgress(Stage, 1, "Parsed"));
            return parsed with { Info = parsed.Info with { SourceFormat = request.File.Extension, ParserId = Descriptor.Id, ParserVersion = Descriptor.Version } };
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutPortException($"The remote parsing service took longer than {options.Timeout}.", exception);
        }
        catch (HttpRequestException exception)
        {
            throw new TransientPortException($"The remote parsing service cannot be reached: {exception.Message}", exception);
        }
        catch (JsonException exception)
        {
            throw new PermanentPortException($"The remote parsing service answered with JSON that cannot be read: {exception.Message}", exception);
        }
    }

    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var reason = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        throw response.StatusCode switch
        {
            HttpStatusCode.TooManyRequests => new ThrottledPortException($"The remote parsing service is throttling requests: {reason}", response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(10)),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new AuthenticationPortException($"The remote parsing service refused the key: {reason}"),
            >= HttpStatusCode.InternalServerError => new TransientPortException($"The remote parsing service failed with {(int)response.StatusCode}: {reason}"),
            _ => new PermanentPortException($"The remote parsing service refused the file with {(int)response.StatusCode}: {reason}"),
        };
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private HttpRequestMessage Message(HttpMethod method, Uri address, HttpContent? content = null)
    {
        var message = new HttpRequestMessage(method, address) { Content = content };
        if (!string.IsNullOrEmpty(options.ApiKey))
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
        }

        return message;
    }

    private async Task<string> SubmitAsync(HttpClient client, Uri endpoint, bool docling, byte[] bytes, ParseRequest request, CancellationToken limit, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(request.File.MediaType ?? "application/octet-stream");
        using var formats = new StringContent("md");
        using var settings = new StringContent(request.Options.Settings?.GetRawText() ?? "{}", Encoding.UTF8, "application/json");
        if (docling)
        {
            form.Add(file, "files", request.File.FileName);
            form.Add(formats, "to_formats");
        }
        else
        {
            form.Add(file, "file", request.File.FileName);
            form.Add(settings, "options");
        }

        using var message = Message(HttpMethod.Post, new Uri(endpoint, docling ? "v1/convert/file/async" : "parse"), form);
        using var response = await client.SendAsync(message, limit).ConfigureAwait(false);
        await EnsureAsync(response, cancellationToken).ConfigureAwait(false);
        using var answer = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(limit).ConfigureAwait(false), default, limit).ConfigureAwait(false);
        return Text(answer.RootElement, docling ? "task_id" : "jobId") ?? throw new PermanentPortException("The remote parsing service accepted the file but named no job.");
    }

    private async Task<ParsedDocument> PrismRagResultAsync(HttpClient client, Uri endpoint, string job, CancellationToken limit, CancellationToken cancellationToken)
    {
        var address = new Uri(endpoint, "jobs/" + Uri.EscapeDataString(job));
        while (true)
        {
            using var message = Message(HttpMethod.Get, address);
            using var response = await client.SendAsync(message, limit).ConfigureAwait(false);
            await EnsureAsync(response, cancellationToken).ConfigureAwait(false);
            using var answer = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(limit).ConfigureAwait(false), default, limit).ConfigureAwait(false);
            switch (Text(answer.RootElement, "status"))
            {
                case "succeeded":
                    return answer.RootElement.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object
                        ? ParsedDocumentSerializer.Deserialize(result.GetRawText())
                        : throw new PermanentPortException("The remote parsing service finished the job without a result.");
                case "failed":
                    throw new PermanentPortException($"The remote parsing service could not parse the file: {Text(answer.RootElement, "error") ?? "no reason given"}");
            }

            await Task.Delay(options.PollInterval, time, limit).ConfigureAwait(false);
        }
    }

    private async Task<ParsedDocument> DoclingResultAsync(HttpClient client, Uri endpoint, string task, ParseRequest request, CancellationToken limit, CancellationToken cancellationToken)
    {
        while (true)
        {
            using var poll = Message(HttpMethod.Get, new Uri(endpoint, "v1/status/poll/" + Uri.EscapeDataString(task)));
            using var polled = await client.SendAsync(poll, limit).ConfigureAwait(false);
            await EnsureAsync(polled, cancellationToken).ConfigureAwait(false);
            using var status = await JsonDocument.ParseAsync(await polled.Content.ReadAsStreamAsync(limit).ConfigureAwait(false), default, limit).ConfigureAwait(false);
            var state = Text(status.RootElement, "task_status");
            if (state is "failure" or "revoked")
            {
                throw new PermanentPortException($"The docling service could not convert the file ({state}).");
            }

            if (state == "success")
            {
                break;
            }

            await Task.Delay(options.PollInterval, time, limit).ConfigureAwait(false);
        }

        using var fetch = Message(HttpMethod.Get, new Uri(endpoint, "v1/result/" + Uri.EscapeDataString(task)));
        using var fetched = await client.SendAsync(fetch, limit).ConfigureAwait(false);
        await EnsureAsync(fetched, cancellationToken).ConfigureAwait(false);
        using var result = await JsonDocument.ParseAsync(await fetched.Content.ReadAsStreamAsync(limit).ConfigureAwait(false), default, limit).ConfigureAwait(false);
        var markdown = result.RootElement.TryGetProperty("document", out var document) ? Text(document, "md_content") : null;
        if (markdown is null)
        {
            throw new PermanentPortException("The docling service gave no Markdown for the file.");
        }

        // The Markdown is read as the Markdown parser reads a file of its own.
        var bytes = Encoding.UTF8.GetBytes(markdown);
        using var content = new MemoryStream(bytes, writable: false);
        return await new MarkdownParser().ParseAsync(
            request with { File = request.File with { Extension = "md", Length = bytes.Length }, Content = content },
            new Progress<StageProgress>(_ => { }),
            cancellationToken).ConfigureAwait(false);
    }
}
