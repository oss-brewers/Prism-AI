using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Infrastructure.ParserHosting;

/// <summary>
/// A page renderer that runs in the parser host (WP-5.6), made to look like any other: it copies the source into a private
/// folder, has a leased process render the pages there, reads the images the process wrote and removes the folder. A
/// process that fails on a file fails the rendering as transient the first time and as permanent the second.
/// </summary>
/// <param name="renderer">The renderer, as this host loaded it: its descriptor.</param>
/// <param name="pool">The processes.</param>
/// <param name="poison">The inputs that made a process fail before.</param>
/// <param name="options">The temporary folder and the pixel limit.</param>
public sealed class OutOfProcessPageRenderer(IPageRenderer renderer, ParserHostPool pool, PoisonInputTracker poison, ParserHostOptions options) : IPageRenderer
{
    /// <inheritdoc />
    public PageRendererDescriptor Descriptor => renderer.Descriptor;

    /// <inheritdoc />
    public async Task<IReadOnlyList<PageImage>> RenderAsync(PageRenderRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var directory = PrivateDirectory.Create(options.TemporaryDirectory);
        try
        {
            var source = Path.Combine(directory, string.IsNullOrEmpty(request.File.Extension) ? OutOfProcessParser.SourceName : $"{OutOfProcessParser.SourceName}.{request.File.Extension}");
            var digest = await ParserHostCalls.CopyAsync(request.Content, source, cancellationToken).ConfigureAwait(false);
            var output = Directory.CreateDirectory(Path.Combine(directory, OutOfProcessParser.OutputName)).FullName;
            var message = new RenderPagesMessage
            {
                RendererId = renderer.Descriptor.Id,
                File = new ParserHostFile(request.File.FileName, request.File.Extension, request.File.Length, request.File.MediaType, digest),
                SourcePath = source,
                OutputDirectory = output,
                PageIndexes = request.PageIndexes,
                Dpi = request.Dpi,
            };

            var result = await ParserHostCalls.RunAsync(pool, poison, message, digest, "render the pages", cancellationToken).ConfigureAwait(false);
            if (result.ResultFile is null)
            {
                return [];
            }

            List<RenderedPage> pages;
            try
            {
                pages = JsonSerializer.Deserialize<List<RenderedPage>>(await File.ReadAllBytesAsync(ParserHostCalls.Inside(output, result.ResultFile), cancellationToken).ConfigureAwait(false), ParserHostProtocol.SerializerOptions) ?? [];
            }
            catch (JsonException exception)
            {
                throw new PermanentPortException($"The parser host wrote a list of pages that cannot be read: {exception.Message}", exception);
            }

            var images = new List<PageImage>();
            foreach (var page in pages)
            {
                var data = await File.ReadAllBytesAsync(ParserHostCalls.Inside(output, page.File), cancellationToken).ConfigureAwait(false);
                images.Add(new PageImage(page.PageIndex, data, page.MediaType, page.Width, page.Height, page.Dpi));
            }

            return images;
        }
        finally
        {
            await PrivateDirectory.DeleteAsync(directory, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
