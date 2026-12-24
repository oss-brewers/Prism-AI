using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Infrastructure.ParserHosting;

/// <summary>
/// A thumbnail renderer that runs in the parser host (WP-5.5), made to look like any other: it copies the source into a
/// private folder, has a leased process render it there, reads the image the process wrote, and removes the folder
/// whatever happened. A process that fails on a file fails the rendering as transient the first time and as permanent the
/// second, as a parse does.
/// </summary>
/// <param name="renderer">The renderer, as this host loaded it: its descriptor.</param>
/// <param name="pool">The processes.</param>
/// <param name="poison">The inputs that made a process fail before.</param>
/// <param name="options">The temporary folder.</param>
public sealed class OutOfProcessThumbnailRenderer(IThumbnailRenderer renderer, ParserHostPool pool, PoisonInputTracker poison, ParserHostOptions options) : IThumbnailRenderer
{
    /// <inheritdoc />
    public ThumbnailRendererDescriptor Descriptor => renderer.Descriptor;

    /// <inheritdoc />
    public async Task<Thumbnail?> RenderAsync(ThumbnailRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var directory = PrivateDirectory.Create(options.TemporaryDirectory);
        try
        {
            var source = Path.Combine(directory, string.IsNullOrEmpty(request.File.Extension) ? OutOfProcessParser.SourceName : $"{OutOfProcessParser.SourceName}.{request.File.Extension}");
            var digest = await ParserHostCalls.CopyAsync(request.Content, source, cancellationToken).ConfigureAwait(false);
            var output = Directory.CreateDirectory(Path.Combine(directory, OutOfProcessParser.OutputName)).FullName;
            var message = new ThumbnailMessage
            {
                RendererId = renderer.Descriptor.Id,
                File = new ParserHostFile(request.File.FileName, request.File.Extension, request.File.Length, request.File.MediaType, digest),
                SourcePath = source,
                OutputDirectory = output,
                MaximumEdge = request.MaximumEdge,
            };

            var result = await ParserHostCalls.RunAsync(pool, poison, message, digest, "make the thumbnail", cancellationToken).ConfigureAwait(false);
            if (result.ResultFile is null)
            {
                return null;
            }

            ThumbnailResult described;
            try
            {
                described = JsonSerializer.Deserialize<ThumbnailResult>(await File.ReadAllBytesAsync(ParserHostCalls.Inside(output, result.ResultFile), cancellationToken).ConfigureAwait(false), ParserHostProtocol.SerializerOptions)
                    ?? throw new PermanentPortException("The parser host wrote an empty thumbnail description.");
            }
            catch (JsonException exception)
            {
                throw new PermanentPortException($"The parser host wrote a thumbnail description that cannot be read: {exception.Message}", exception);
            }

            var image = await File.ReadAllBytesAsync(ParserHostCalls.Inside(output, described.File), cancellationToken).ConfigureAwait(false);
            return new Thumbnail(image, described.MediaType, described.Width, described.Height);
        }
        finally
        {
            await PrivateDirectory.DeleteAsync(directory, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
