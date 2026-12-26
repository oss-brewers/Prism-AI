using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Plugins.Parsing.Text;

namespace PrismRag.Plugins.Parsing.DocumentIntelligence;

/// <summary>The settings of <c>parsing.document-intelligence</c>, read from <c>Prism:Rag:Plugins:Catalogue:parsing.document-intelligence</c>.</summary>
public sealed class DocumentIntelligenceOptions
{
    /// <summary>The address of the service, such as <c>https://example.cognitiveservices.azure.com/</c>; the parser is unavailable without one.</summary>
    public Uri? Endpoint { get; set; }

    /// <summary>The key of the service, sent as <c>Ocp-Apim-Subscription-Key</c>.</summary>
    public string? ApiKey { get; set; }

    /// <summary>The analysis model.</summary>
    [Required]
    public string Model { get; set; } = "prebuilt-layout";

    /// <summary>The version of the service's API.</summary>
    [Required]
    public string ApiVersion { get; set; } = "2024-11-30";

    /// <summary>How long to wait between two polls when the service does not say.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How long an analysis may take.</summary>
    [Range(typeof(TimeSpan), "00:00:05", "02:00:00")]
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(10);
}

/// <summary>
/// A cloud document-analysis service (design document 05, section 6.1; FR-PARSE-013): the file is sent to the layout model,
/// the operation polled until it ends, and the result mapped to the common model. Paragraphs take their kind from their
/// role (a title or section heading becomes a heading, a page header, footer or number a running header or footer); tables
/// keep their cells and spans; figures give their captions; each block is placed on its page by the bounding polygon of its
/// first region, in points. A refusal for too many requests surfaces as <see cref="ThrottledPortException"/>.
/// </summary>
/// <param name="clients">The HTTP clients; the client <see cref="ClientName"/> is used.</param>
/// <param name="options">The settings.</param>
/// <param name="time">The clock the polls wait on.</param>
public sealed class DocumentIntelligenceParser(IHttpClientFactory clients, DocumentIntelligenceOptions options, TimeProvider time) : IDocumentParser, IParserAvailability
{
    /// <summary>The name of the HTTP client.</summary>
    public const string ClientName = "parsing.document-intelligence";

    /// <summary>The largest file the service takes.</summary>
    public const long MaximumBytes = 500L * 1024 * 1024;

    private const string Stage = "parse";

    /// <inheritdoc />
    public ParserDescriptor Descriptor { get; } = new()
    {
        Id = "document-intelligence.layout",
        DisplayName = "Document Intelligence (cloud)",
        Version = "1.0",
        Formats = ["pdf", "png", "jpg", "jpeg", "tif", "tiff", "bmp", "docx", "xlsx", "pptx", "html"],
        Isolation = IsolationMode.Remote,
        ProducesPositions = true,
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
        var endpoint = options.Endpoint ?? throw new PermanentPortException("The document-analysis service has no endpoint configured.");
        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            await request.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            bytes = buffer.ToArray();
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(options.Timeout);
        var client = clients.CreateClient(ClientName);
        var analyze = new Uri(endpoint, string.Create(CultureInfo.InvariantCulture, $"documentintelligence/documentModels/{Uri.EscapeDataString(options.Model)}:analyze?api-version={Uri.EscapeDataString(options.ApiVersion)}"));
        Uri operation;
        try
        {
            using var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using var post = new HttpRequestMessage(HttpMethod.Post, analyze) { Content = content };
            Authorize(post);
            using var accepted = await client.SendAsync(post, limit.Token).ConfigureAwait(false);
            await EnsureAsync(accepted, cancellationToken).ConfigureAwait(false);
            operation = accepted.Headers.TryGetValues("Operation-Location", out var locations) && Uri.TryCreate(locations.FirstOrDefault(), UriKind.Absolute, out var location)
                ? location
                : throw new PermanentPortException("The document-analysis service accepted the file but named no operation to poll.");
            progress.Report(new StageProgress(Stage, 0.1, "Submitted"));

            while (true)
            {
                using var get = new HttpRequestMessage(HttpMethod.Get, operation);
                Authorize(get);
                using var polled = await client.SendAsync(get, limit.Token).ConfigureAwait(false);
                await EnsureAsync(polled, cancellationToken).ConfigureAwait(false);
                using var document = await JsonDocument.ParseAsync(await polled.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false), default, limit.Token).ConfigureAwait(false);
                var status = document.RootElement.TryGetProperty("status", out var value) ? value.GetString() : null;
                switch (status)
                {
                    case "succeeded":
                        progress.Report(new StageProgress(Stage, 0.9, "Analysed"));
                        var parsed = Map(document.RootElement.GetProperty("analyzeResult"), request.Options.RemoveHeadersAndFooters, Descriptor, request.File.Extension);
                        progress.Report(new StageProgress(Stage, 1, "Parsed"));
                        return parsed;
                    case "failed" or "canceled":
                        var error = document.RootElement.TryGetProperty("error", out var failure) && failure.TryGetProperty("message", out var message) ? message.GetString() : "no reason given";
                        throw new PermanentPortException($"The document-analysis service could not analyse the file: {error}");
                }

                var wait = polled.Headers.RetryAfter?.Delta ?? options.PollInterval;
                await Task.Delay(wait, time, limit.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutPortException($"The document-analysis service took longer than {options.Timeout}.", exception);
        }
        catch (HttpRequestException exception)
        {
            throw new TransientPortException($"The document-analysis service cannot be reached: {exception.Message}", exception);
        }
        catch (JsonException exception)
        {
            throw new PermanentPortException($"The document-analysis service answered with JSON that cannot be read: {exception.Message}", exception);
        }
    }

    /// <summary>The common model of an analysis result.</summary>
    public static ParsedDocument Map(JsonElement result, bool removeHeadersAndFooters, ParserDescriptor descriptor, string sourceFormat)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var scales = Array(result, "pages").ToDictionary(page => page.GetProperty("pageNumber").GetInt32(), page => Text(page, "unit") == "inch" ? 72.0 : 1.0);

        // The paragraphs a table or a figure holds are read with it, not again on their own.
        var held = new HashSet<int>();
        foreach (var element in Array(result, "tables").SelectMany(table => Array(table, "cells").SelectMany(cell => Array(cell, "elements")).Concat(Elements(table, "caption")))
            .Concat(Array(result, "figures").SelectMany(figure => Array(figure, "elements").Concat(Elements(figure, "caption")))))
        {
            if (element.GetString() is { } pointer && pointer.StartsWith("/paragraphs/", StringComparison.Ordinal) && int.TryParse(pointer.AsSpan(12), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                held.Add(index);
            }
        }

        var items = new List<(int Offset, Func<int, Block?> Make)>();
        var paragraphs = Array(result, "paragraphs").ToList();
        for (var index = 0; index < paragraphs.Count; index++)
        {
            if (held.Contains(index))
            {
                continue;
            }

            var paragraph = paragraphs[index];
            var text = Text(paragraph, "content")?.Trim() ?? string.Empty;
            if (text.Length == 0)
            {
                continue;
            }

            var position = Place(paragraph, scales);
            Block? Make(int order) => Text(paragraph, "role") switch
            {
                "title" => new HeadingBlock(1, text) { Order = order, Position = position },
                "sectionHeading" => new HeadingBlock(2, text) { Order = order, Position = position },
                "pageHeader" => removeHeadersAndFooters ? null : new HeaderFooterBlock(true, text) { Order = order, Position = position },
                "pageFooter" or "pageNumber" => removeHeadersAndFooters ? null : new HeaderFooterBlock(false, text) { Order = order, Position = position },
                _ => new ParagraphBlock(text) { Order = order, Position = position },
            };
            items.Add((Offset(paragraph), Make));
        }

        foreach (var table in Array(result, "tables"))
        {
            var cells = Array(table, "cells").Select(cell => new TableCell(
                cell.GetProperty("rowIndex").GetInt32(),
                cell.GetProperty("columnIndex").GetInt32(),
                Text(cell, "content")?.Trim() ?? string.Empty,
                cell.TryGetProperty("rowSpan", out var rows) ? rows.GetInt32() : 1,
                cell.TryGetProperty("columnSpan", out var columns) ? columns.GetInt32() : 1,
                Text(cell, "kind") is "columnHeader" or "rowHeader" or "stubHead")).ToList();
            var caption = table.TryGetProperty("caption", out var captionElement) ? Text(captionElement, "content")?.Trim() : null;
            var position = Place(table, scales);
            items.Add((Offset(table), order => (Block?)new TableBlock(TableHtml.Of(cells), cells, caption) { Order = order, Position = position }));
        }

        foreach (var figure in Array(result, "figures"))
        {
            if (figure.TryGetProperty("caption", out var caption) && Text(caption, "content")?.Trim() is { Length: > 0 } text)
            {
                var position = Place(figure, scales);
                items.Add((Offset(figure), order => (Block?)new ParagraphBlock(text) { Order = order, Position = position }));
            }
        }

        var blocks = new List<Block>();
        foreach (var (_, make) in items.OrderBy(item => item.Offset))
        {
            if (make(blocks.Count) is { } block)
            {
                blocks.Add(block);
            }
        }

        return new ParsedDocument
        {
            Info = new DocumentInfo
            {
                SourceFormat = sourceFormat,
                ParserId = descriptor.Id,
                ParserVersion = descriptor.Version,
                PageCount = scales.Count,
                Language = Array(result, "languages").Select(language => Text(language, "locale")).FirstOrDefault(),
            },
            Blocks = blocks,
        };
    }

    /// <summary>The box of a polygon of corners, given as x and y in turn, scaled to points.</summary>
    public static BoundingBox Box(IReadOnlyList<double> polygon, double scale)
    {
        ArgumentNullException.ThrowIfNull(polygon);
        var xs = polygon.Where((_, index) => index % 2 == 0).ToList();
        var ys = polygon.Where((_, index) => index % 2 == 1).ToList();
        return xs.Count == 0 || ys.Count == 0 ? default : new BoundingBox(xs.Min() * scale, ys.Min() * scale, xs.Max() * scale, ys.Max() * scale);
    }

    private static JsonElement[] Array(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array ? [.. array.EnumerateArray()] : [];

    private static JsonElement[] Elements(JsonElement element, string child) =>
        element.TryGetProperty(child, out var inner) ? Array(inner, "elements") : [];

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int Offset(JsonElement element) =>
        Array(element, "spans").Select(span => span.GetProperty("offset").GetInt32()).DefaultIfEmpty(int.MaxValue).Min();

    private static Position? Place(JsonElement element, IReadOnlyDictionary<int, double> scales)
    {
        var region = Array(element, "boundingRegions").FirstOrDefault();
        if (region.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var page = region.GetProperty("pageNumber").GetInt32();
        var polygon = Array(region, "polygon").Select(point => point.GetDouble()).ToList();
        return new Position(page - 1, Box(polygon, scales.GetValueOrDefault(page, 1.0)));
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
            HttpStatusCode.TooManyRequests => new ThrottledPortException($"The document-analysis service is throttling requests: {reason}", response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(10)),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new AuthenticationPortException($"The document-analysis service refused the key: {reason}"),
            >= HttpStatusCode.InternalServerError => new TransientPortException($"The document-analysis service failed with {(int)response.StatusCode}: {reason}"),
            _ => new PermanentPortException($"The document-analysis service refused the file with {(int)response.StatusCode}: {reason}"),
        };
    }

    private void Authorize(HttpRequestMessage message)
    {
        if (!string.IsNullOrEmpty(options.ApiKey))
        {
            message.Headers.Add("Ocp-Apim-Subscription-Key", options.ApiKey);
        }
    }
}
