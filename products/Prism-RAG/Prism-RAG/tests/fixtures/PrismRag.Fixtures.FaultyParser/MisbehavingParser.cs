using System.Runtime.InteropServices;
using System.Text;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Storage;
using PrismRag.Fixtures.FaultyParser;

[assembly: PrismRagPlugin(typeof(FaultyParserPlugin))]

namespace PrismRag.Fixtures.FaultyParser;

/// <summary>The plugin of the faulty parser.</summary>
public sealed class FaultyParserPlugin : IPrismRagPlugin
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "fixture.faulty-parser";

    /// <inheritdoc />
    public PluginManifest Manifest { get; } = new()
    {
        Id = PluginId,
        DisplayName = "Faulty parser (fixture)",
        Version = new Version(1, 0, 0),
        ContractVersion = ContractVersion.Current,
        Implements = [PortId.DocumentParser],
        Stability = PluginStability.Experimental,
    };

    /// <inheritdoc />
    public void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddDocumentParser<MisbehavingParser>();
    }
}

/// <summary>
/// Reads <c>.fault</c> files, and <c>.eml</c> files, which the platform accepts for upload and no shipped parser reads
/// before WP-5.4, so that an ingestion test can upload one. The first line of the file says what to do: <c>ok</c> (a paragraph of the rest, an image, two progress
/// reports), <c>crash</c>, <c>hang</c> (ignoring cancellation), <c>wait</c> (until cancelled), <c>allocate</c> (native
/// memory without end), <c>oom</c> (managed memory past the heap limit), <c>transient</c>, <c>permanent</c>, <c>throw</c>.
/// <c>crash</c> writes <see cref="Diagnostic"/> to standard error first.
/// </summary>
public sealed class MisbehavingParser(IBlobStore blobs) : IDocumentParser
{
    /// <summary>The id of the parser.</summary>
    public const string ParserId = "fixture.faulty";

    /// <summary>What a crash writes to standard error before it exits.</summary>
    public const string Diagnostic = "fixture: the native library failed at page 3";

    /// <summary>The exit code of a crash.</summary>
    public const int CrashExitCode = 134;

    /// <inheritdoc />
    public ParserDescriptor Descriptor { get; } = new()
    {
        Id = ParserId,
        DisplayName = "Faulty parser",
        Version = "1.0.0",
        Formats = ["fault", "eml"],
        Isolation = IsolationMode.ParserHost,
    };

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options) => file?.Extension is "fault" or "eml";

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        using var reader = new StreamReader(request.Content, Encoding.UTF8, leaveOpen: true);
        var behaviour = (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false))?.Trim() ?? "ok";
        var rest = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        switch (behaviour)
        {
            case "crash":
                await Console.Error.WriteLineAsync(Diagnostic, cancellationToken).ConfigureAwait(false);
                await Console.Error.FlushAsync(cancellationToken).ConfigureAwait(false);
                Environment.Exit(CrashExitCode);
                break;
            case "hang":
                await Task.Delay(Timeout.Infinite, CancellationToken.None).ConfigureAwait(false);
                break;
            case "wait":
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                break;
            case "allocate":
                AllocateNativeMemory();
                break;
            case "oom":
                AllocateManagedMemory();
                break;
            case "transient":
                throw new TransientPortException("The fixture's service is busy.");
            case "permanent":
                throw new PermanentPortException("The fixture cannot read this file.");
            case "throw":
                throw new InvalidOperationException("The fixture broke.");
            default:
                break;
        }

        progress.Report(new StageProgress("parse", 0.5, "halfway"));
        var image = BlobKey.DocumentImage(request.Workspace, request.Document, new string('a', 64), "png");
        using (var content = new MemoryStream([0x89, 0x50, 0x4E, 0x47, 1, 2, 3]))
        {
            await blobs.PutAsync(image, content, new BlobPutOptions { ContentType = "image/png" }, cancellationToken).ConfigureAwait(false);
        }

        progress.Report(new StageProgress("parse", 1.0, "done"));
        return new ParsedDocument
        {
            Info = new DocumentInfo { SourceFormat = "fault", ParserId = ParserId, PageCount = 1 },
            Blocks = [new ParagraphBlock(rest.Trim()) { Order = 0 }, new FigureBlock("img-1", "A figure") { Order = 1 }],
            Images = [new ImageAsset("img-1", image, "image/png", 1, 1)],
        };
    }

    // Native memory, touched so that it counts as resident, until the watchdog stops the process; at 8 GiB it stops
    // allocating and waits, so that a broken watchdog cannot take the machine down.
    private static void AllocateNativeMemory()
    {
        const int Chunk = 32 * 1024 * 1024;
        var blocks = new List<IntPtr>();
        for (var total = 0L; total < 8L * 1024 * 1024 * 1024; total += Chunk)
        {
            var block = Marshal.AllocHGlobal(Chunk);
            for (var offset = 0; offset < Chunk; offset += 4096)
            {
                Marshal.WriteByte(block, offset, 1);
            }

            blocks.Add(block);
            Thread.Sleep(5);
        }

        Thread.Sleep(Timeout.Infinite);
        GC.KeepAlive(blocks);
    }

    private static void AllocateManagedMemory()
    {
        var blocks = new List<byte[]>();
        while (true)
        {
            var block = new byte[16 * 1024 * 1024];
            Array.Fill(block, (byte)1);
            blocks.Add(block);
        }
    }
}
