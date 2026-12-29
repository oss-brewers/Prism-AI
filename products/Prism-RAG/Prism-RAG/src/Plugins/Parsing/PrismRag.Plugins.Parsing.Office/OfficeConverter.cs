using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Headers;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Plugins.Parsing.Office;

/// <summary>
/// Converts a legacy Office file (DOC, XLS, PPT) to its OpenXML form (DOCX, XLSX, PPTX), for the files the legacy readers
/// cannot read (design document 05, section 7). Optional: without one, such a file fails with guidance.
/// </summary>
public interface IOfficeConverter
{
    /// <summary>Converts a file.</summary>
    /// <param name="content">The legacy file.</param>
    /// <param name="sourceFormat">Its format: <c>doc</c>, <c>xls</c> or <c>ppt</c>.</param>
    /// <param name="targetFormat">The format to convert to: <c>docx</c>, <c>xlsx</c> or <c>pptx</c>.</param>
    /// <param name="cancellationToken">Cancels the conversion.</param>
    /// <returns>The converted file.</returns>
    /// <exception cref="PermanentPortException">The converter cannot convert the file.</exception>
    /// <exception cref="TransientPortException">The converter cannot be reached now.</exception>
    Task<byte[]> ConvertAsync(ReadOnlyMemory<byte> content, string sourceFormat, string targetFormat, CancellationToken cancellationToken);
}

/// <summary>The settings of <c>parsing.office</c>, read from <c>Prism:Rag:Plugins:Catalogue:parsing.office</c>.</summary>
public sealed class OfficeParsingOptions
{
    /// <summary>
    /// The address of the converter sidecar, or null for none. The sidecar takes a <c>POST</c> of the file as
    /// <c>multipart/form-data</c> (the part <c>file</c>, named with its extension) with the query <c>?to=docx</c> (or
    /// <c>xlsx</c>, <c>pptx</c>) and answers with the converted file.
    /// </summary>
    public Uri? ConverterEndpoint { get; set; }

    /// <summary>How long a conversion may take.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan ConverterTimeout { get; set; } = TimeSpan.FromMinutes(2);
}

/// <summary>
/// The converter sidecar over HTTP (a headless office suite behind a small HTTP front), with the resilience pipeline's
/// retries and the configured time limit. A refusal (4xx) is permanent; an unreachable or failing sidecar (5xx) is transient.
/// </summary>
/// <param name="clients">The HTTP clients; the client <see cref="ClientName"/> is used.</param>
/// <param name="options">The settings, with the converter's address.</param>
public sealed class RemoteOfficeConverter(IHttpClientFactory clients, OfficeParsingOptions options) : IOfficeConverter
{
    /// <summary>The name of the HTTP client.</summary>
    public const string ClientName = "parsing.office.converter";

    /// <inheritdoc />
    public async Task<byte[]> ConvertAsync(ReadOnlyMemory<byte> content, string sourceFormat, string targetFormat, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourceFormat);
        ArgumentNullException.ThrowIfNull(targetFormat);
        var endpoint = options.ConverterEndpoint ?? throw new InvalidOperationException("No converter is configured.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.ConverterTimeout);
        var client = clients.CreateClient(ClientName);
        using var form = new MultipartFormDataContent();
        using var file = new ReadOnlyMemoryContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "source." + sourceFormat);
        var address = new UriBuilder(endpoint) { Query = "to=" + Uri.EscapeDataString(targetFormat) }.Uri;
        HttpResponseMessage response;
        try
        {
            response = await client.PostAsync(address, form, timeout.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new TransientPortException($"The office converter at {endpoint} cannot be reached: {exception.Message}", exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TransientPortException($"The office converter took longer than {options.ConverterTimeout}.", exception);
        }

        using (response)
        {
            if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new TransientPortException($"The office converter failed with {(int)response.StatusCode}.");
            }

            if (!response.IsSuccessStatusCode)
            {
                var reason = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw new PermanentPortException($"The office converter refused the file with {(int)response.StatusCode}: {reason}");
            }

            return await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
