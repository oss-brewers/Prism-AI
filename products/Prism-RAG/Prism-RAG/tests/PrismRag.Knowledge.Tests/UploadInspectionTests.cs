using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using PrismRag.Abstractions.Storage;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

namespace PrismRag.Knowledge.Tests;

/// <summary>
/// The sizes images declare in their headers, read without decoding them (NFR-SEC upload limits): PNG, GIF, BMP, the
/// three WebP forms, JPEG past its metadata, and the largest directory of a TIFF; a header that cannot be read gives
/// nothing, and the parser decides.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ImageHeaderTests
{
    [Fact]
    public void Png__gives_the_size_of_its_header__and_a_zero_dimension_is_no_size()
    {
        ImageHeader.TryRead(Stream(Png(640, 480))).Should().Be((640, 480));
        ImageHeader.TryRead(Stream(Png(0, 480))).Should().BeNull();
    }

    [Fact]
    public void Png__wider_than_a_number_of_the_decoder__is_the_largest()
    {
        ImageHeader.TryRead(Stream(Png(uint.MaxValue, 2))).Should().Be((int.MaxValue, 2));
    }

    [Theory]
    [InlineData("GIF87a")]
    [InlineData("GIF89a")]
    public void Gif__gives_its_logical_screen(string signature)
    {
        var bytes = new byte[16];
        Encoding.ASCII.GetBytes(signature).CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), 320);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), 200);

        ImageHeader.TryRead(Stream(bytes)).Should().Be((320, 200));
    }

    [Fact]
    public void Bmp__gives_its_size__a_top_down_image_too()
    {
        var bytes = new byte[32];
        "BM"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), 800);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), -600);

        ImageHeader.TryRead(Stream(bytes)).Should().Be((800, 600));
    }

    [Fact]
    public void WebP__extended__lossless_and_lossy__give_their_sizes__and_another_chunk_gives_none()
    {
        var extended = WebP("VP8X");
        WriteUInt24(extended, 24, 1919);
        WriteUInt24(extended, 27, 1079);
        var lossless = WebP("VP8L");
        lossless[20] = 0x2F;
        BinaryPrimitives.WriteUInt32LittleEndian(lossless.AsSpan(21), (uint)(99 | (49 << 14)));
        var lossy = WebP("VP8 ");
        lossy[23] = 0x9D;
        lossy[24] = 0x01;
        lossy[25] = 0x2A;
        BinaryPrimitives.WriteUInt16LittleEndian(lossy.AsSpan(26), 1024);
        BinaryPrimitives.WriteUInt16LittleEndian(lossy.AsSpan(28), 768);
        var lossyWithoutStartCode = WebP("VP8 ");
        var losslessWithoutSignature = WebP("VP8L");

        ImageHeader.TryRead(Stream(extended)).Should().Be((1920, 1080));
        ImageHeader.TryRead(Stream(lossless)).Should().Be((100, 50));
        ImageHeader.TryRead(Stream(lossy)).Should().Be((1024, 768));
        ImageHeader.TryRead(Stream(lossyWithoutStartCode)).Should().BeNull();
        ImageHeader.TryRead(Stream(losslessWithoutSignature)).Should().BeNull();
        ImageHeader.TryRead(Stream(WebP("ALPH"))).Should().BeNull();
    }

    [Fact]
    public void Jpeg__gives_the_first_frame_past_its_metadata_and_tables()
    {
        var jpeg = Jpeg(Segment(0xE0, new byte[14]), Segment(0xC4, new byte[20]), Frame(0xC2, width: 4032, height: 3024));

        ImageHeader.TryRead(Stream(jpeg)).Should().Be((4032, 3024));
    }

    [Fact]
    public void Jpeg__a_broken_or_truncated_segment__or_a_stream_that_cannot_seek__gives_nothing()
    {
        var shortLength = Jpeg([0xFF, 0xE1, 0x00, 0x01]);
        byte[] truncatedFrame = [0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x11, 0x08];
        var ended = Jpeg(Segment(0xE0, new byte[4]));

        ImageHeader.TryRead(Stream(shortLength)).Should().BeNull();
        ImageHeader.TryRead(Stream(truncatedFrame)).Should().BeNull();
        ImageHeader.TryRead(Stream(ended)).Should().BeNull();
        ImageHeader.TryRead(new ForwardOnly(Jpeg(Frame(0xC0, 10, 10)))).Should().BeNull();
    }

    [Fact]
    public void Tiff__gives_the_largest_of_its_directories__in_either_byte_order()
    {
        var little = Tiff(littleEndian: true, [(256, 3, 100), (257, 4, 50), (259, 3, 1)], [(256, 4, 3000), (257, 3, 2000)]);
        var big = Tiff(littleEndian: false, [(256, 4, 640), (257, 4, 480)], [(256, 3, 32), (257, 3, 32)]);

        ImageHeader.TryRead(Stream(little)).Should().Be((3000, 2000));
        ImageHeader.TryRead(Stream(big)).Should().Be((640, 480));
    }

    [Fact]
    public void Tiff__truncated_directories_or_a_stream_that_cannot_seek__give_what_was_read_or_nothing()
    {
        var full = Tiff(littleEndian: true, [(256, 4, 300), (257, 4, 200)], [(256, 4, 3000), (257, 4, 2000)]);
        var withoutSecondEntries = full[..(8 + 2 + (2 * 12) + 4 + 2 + 12)];
        var withoutNextOffset = full[..(8 + 2 + (2 * 12) + 2)];
        var withoutCount = full[..(8 + 2 + (2 * 12) + 4 + 1)];
        var widthOnly = Tiff(littleEndian: true, [(256, 4, 300)]);

        ImageHeader.TryRead(Stream(withoutSecondEntries)).Should().Be((300, 200));
        ImageHeader.TryRead(Stream(withoutNextOffset)).Should().Be((300, 200));
        ImageHeader.TryRead(Stream(withoutCount)).Should().Be((300, 200));
        ImageHeader.TryRead(Stream(widthOnly)).Should().BeNull("an image without a height declares no size");
        ImageHeader.TryRead(new ForwardOnly(full)).Should().BeNull();
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x37 })]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47 })]
    public void Another_format_or_too_short_a_header__gives_nothing(byte[] bytes) =>
        ImageHeader.TryRead(Stream(bytes)).Should().BeNull();

    private static MemoryStream Stream(byte[] bytes) => new(bytes);

    private static byte[] Png(uint width, uint height)
    {
        var bytes = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 13);
        "IHDR"u8.CopyTo(bytes.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), width);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), height);
        return bytes;
    }

    private static byte[] WebP(string chunk)
    {
        var bytes = new byte[32];
        "RIFF"u8.CopyTo(bytes);
        "WEBP"u8.CopyTo(bytes.AsSpan(8));
        Encoding.ASCII.GetBytes(chunk).CopyTo(bytes, 12);
        return bytes;
    }

    private static void WriteUInt24(byte[] bytes, int offset, int value)
    {
        bytes[offset] = (byte)value;
        bytes[offset + 1] = (byte)(value >> 8);
        bytes[offset + 2] = (byte)(value >> 16);
    }

    private static byte[] Jpeg(params byte[][] segments) => [0xFF, 0xD8, .. segments.SelectMany(segment => segment), .. new byte[32]];

    private static byte[] Segment(byte marker, byte[] payload)
    {
        var length = payload.Length + 2;
        return [0xFF, marker, (byte)(length >> 8), (byte)length, .. payload];
    }

    private static byte[] Frame(byte marker, int width, int height) =>
        [0xFF, marker, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, .. new byte[12]];

    // A TIFF whose directories follow one another after the header, each with its entries and the offset of the next.
    private static byte[] Tiff(bool littleEndian, params (ushort Tag, ushort Type, uint Value)[][] directories)
    {
        var bytes = new List<byte>();
        bytes.AddRange(littleEndian ? [0x49, 0x49, 0x2A, 0x00] : [0x4D, 0x4D, 0x00, 0x2A]);
        bytes.AddRange(U32(8));
        for (var index = 0; index < directories.Length; index++)
        {
            var entries = directories[index];
            bytes.AddRange(U16((ushort)entries.Length));
            foreach (var (tag, type, value) in entries)
            {
                bytes.AddRange(U16(tag));
                bytes.AddRange(U16(type));
                bytes.AddRange(U32(1));
                bytes.AddRange(type == 3 ? [.. U16((ushort)value), 0, 0] : U32(value));
            }

            var next = index + 1 < directories.Length ? (uint)(bytes.Count + 4) : 0u;
            bytes.AddRange(U32(next));
        }

        return [.. bytes];

        byte[] U16(ushort value)
        {
            var buffer = new byte[2];
            if (littleEndian)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(buffer, value);
            }
            else
            {
                BinaryPrimitives.WriteUInt16BigEndian(buffer, value);
            }

            return buffer;
        }

        byte[] U32(uint value)
        {
            var buffer = new byte[4];
            if (littleEndian)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(buffer, value);
            }

            return buffer;
        }
    }

    /// <summary>A stream that reads forward only, as a network stream does.</summary>
    private sealed class ForwardOnly(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}

/// <summary>
/// The checks of stored uploads against the deployment's limits: containers walked entry by entry, nested ones in their
/// turn, refused when they hold too many entries, nest too deep, expand too far or too many times; images refused when
/// they declare more pixels than the deployment decodes.
/// </summary>
[Trait("Category", "Unit")]
public sealed class UploadInspectorTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void Archive__within_the_limits__passes__its_folders_not_counted_as_content()
    {
        var archive = Zip(("word/", null), ("word/document.xml", Encoding.UTF8.GetBytes("<w:document/>")));

        UploadInspector.InspectArchive(archive, "report.docx", new UploadOptions(), Cancellation).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Archive__with_more_entries_than_allowed__is_refused()
    {
        var archive = Zip(("a.xml", [1]), ("b.xml", [2]), ("c.xml", [3]));

        var refused = UploadInspector.InspectArchive(archive, "many.docx", new UploadOptions { MaxArchiveEntries = 2 }, Cancellation);

        Message(refused).Should().Contain("more than 2 entries");
    }

    [Fact]
    public void Archive__nesting_containers_deeper_than_allowed__is_refused()
    {
        var inner = Zip(("deep.xml", [1, 2, 3])).ToArray();
        var archive = Zip(("nested.zip", inner));

        var allowed = UploadInspector.InspectArchive(Zip(("nested.zip", inner)), "nested.docx", new UploadOptions { MaxArchiveDepth = 2 }, Cancellation);
        var refused = UploadInspector.InspectArchive(archive, "nested.docx", new UploadOptions { MaxArchiveDepth = 1 }, Cancellation);

        allowed.IsSuccess.Should().BeTrue();
        Message(refused).Should().Contain("nests containers more than 1 deep");
    }

    [Fact]
    public void Archive__expanding_past_the_byte_limit__is_refused()
    {
        var archive = Zip(("big.xml", new byte[4096]));

        var refused = UploadInspector.InspectArchive(archive, "big.docx", new UploadOptions { MaxArchiveExpandedBytes = 1000 }, Cancellation);

        Message(refused).Should().Contain("expands to more than");
    }

    [Fact]
    public void Archive__an_entry_that_expands_too_many_times__is_refused()
    {
        var archive = Zip(("zeros.xml", new byte[2 * 1024 * 1024]));

        var refused = UploadInspector.InspectArchive(archive, "bomb.docx", new UploadOptions { MaxCompressionRatio = 10 }, Cancellation);

        Message(refused).Should().Contain("its entry zeros.xml expands more than 10 times");
    }

    [Fact]
    public void Archive__whose_small_entries_together_expand_too_many_times__is_refused()
    {
        var archive = Zip(("a.xml", new byte[600 * 1024]), ("b.xml", new byte[600 * 1024]));

        var refused = UploadInspector.InspectArchive(archive, "spread.docx", new UploadOptions { MaxCompressionRatio = 10 }, Cancellation);

        Message(refused).Should().Contain("it expands more than 10 times its size");
    }

    [Fact]
    public void Archive__that_is_not_one__is_not_a_readable_container()
    {
        var refused = UploadInspector.InspectArchive(new MemoryStream(Encoding.UTF8.GetBytes("not a zip at all")), "fake.docx", new UploadOptions(), Cancellation);

        Message(refused).Should().Contain("not a readable container");
    }

    [Fact]
    public void Image__declaring_more_pixels_than_allowed__is_refused__and_one_without_a_size_passes()
    {
        var png = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(png, 0);
        "IHDR"u8.CopyTo(png.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16), 20_000);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(20), 20_000);

        var refused = UploadInspector.InspectImage(new MemoryStream(png), "huge.png", new UploadOptions());
        var allowed = UploadInspector.InspectImage(new MemoryStream(png), "huge.png", new UploadOptions { MaxImagePixels = 400_000_000 });
        var unknown = UploadInspector.InspectImage(new MemoryStream([1, 2, 3]), "odd.png", new UploadOptions());

        refused.Error.Code.Should().Be(UploadErrorCodes.ImageTooLarge);
        allowed.IsSuccess.Should().BeTrue();
        unknown.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Inspect__reads_containers_and_images_from_the_store__and_passes_anything_else()
    {
        var store = new InMemoryBlobStore();
        var workspace = WorkspaceId.New();
        var archive = BlobKey.Temporary(workspace, "archive");
        var image = BlobKey.Temporary(workspace, "image");
        await store.PutAsync(archive, new MemoryStream(Encoding.UTF8.GetBytes("not a zip")), null, Cancellation);
        await store.PutAsync(image, new MemoryStream([0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0xFF, 0xFF, 0xFF, 0xFF]), null, Cancellation);
        var inspector = new UploadInspector(store);
        var limits = new UploadOptions { MaxImagePixels = 1000 };

        var container = await inspector.InspectAsync(archive, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "a.docx", limits, Cancellation);
        var epub = await inspector.InspectAsync(archive, "application/epub+zip", "a.epub", limits, Cancellation);
        var picture = await inspector.InspectAsync(image, "image/gif", "a.gif", limits, Cancellation);
        var text = await inspector.InspectAsync(archive, "text/plain", "a.txt", limits, Cancellation);

        Message(container).Should().Contain("not a readable container");
        Message(epub).Should().Contain("not a readable container");
        picture.Error.Code.Should().Be(UploadErrorCodes.ImageTooLarge);
        text.IsSuccess.Should().BeTrue();
        UploadInspector.IsContainer("application/vnd.ms-excel.sheet.macroEnabled.12").Should().BeTrue();
        UploadInspector.IsContainer("application/zip").Should().BeFalse();
    }

    private static string Message(PrismRag.SharedKernel.Result result)
    {
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(UploadErrorCodes.ArchiveRejected);
        return ((PrismRag.SharedKernel.ValidationError)result.Error).Errors["files"].Single();
    }

    private static MemoryStream Zip(params (string Name, byte[]? Content)[] entries)
    {
        var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                if (content is not null)
                {
                    using var stream = entry.Open();
                    stream.Write(content);
                }
            }
        }

        buffer.Position = 0;
        return buffer;
    }
}

/// <summary>
/// The names of imported files (FR-FILE-005) and the previews of each type (FR-FILE-007): the extension of every type the
/// importer knows added to a name without one, a name of nothing but control characters replaced by the host, and the
/// types that are shown as they are, converted, or not at all.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ImportedNameAndPreviewKindTests
{
    [Theory]
    [InlineData("text/html", ".html")]
    [InlineData("application/xhtml+xml", ".html")]
    [InlineData("application/pdf", ".pdf")]
    [InlineData("text/plain", ".txt")]
    [InlineData("text/markdown", ".md")]
    [InlineData("text/csv", ".csv")]
    [InlineData("application/json", ".json")]
    [InlineData("application/xml", ".xml")]
    [InlineData("text/xml", ".xml")]
    [InlineData("IMAGE/PNG", ".png")]
    [InlineData("image/jpeg", ".jpg")]
    [InlineData("image/gif", "")]
    [InlineData("text/calendar", "")]
    [InlineData("application/zip", "")]
    public void A_name_without_an_extension__takes_that_of_its_type(string mediaType, string extension)
    {
        using var response = new HttpResponseMessage { Content = new ByteArrayContent([]) };
        response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);

        UrlImporter.NameOf(response, new Uri("https://example.org/report")).Should().Be("report" + extension);
    }

    [Fact]
    public void A_name_of_control_characters_only__is_the_host()
    {
        using var response = new HttpResponseMessage { Content = new ByteArrayContent([]) };
        response.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileName = "\"\u0001\u0002\"" };

        UrlImporter.NameOf(response, new Uri("https://files.example.org/x")).Should().Be("files.example.org");
    }

    [Theory]
    [InlineData("image/jpeg", "original")]
    [InlineData("image/webp; q=1", "original")]
    [InlineData("audio/wav", "original")]
    [InlineData("video/webm", "original")]
    [InlineData("application/vnd.oasis.opendocument.spreadsheet", "converted")]
    [InlineData("application/vnd.ms-powerpoint", "converted")]
    [InlineData("application/vnd.openxmlformats-officedocument.presentationml.presentation", "converted")]
    [InlineData("TEXT/HTML; charset=utf-8", "converted")]
    [InlineData("text/rtf", null)]
    [InlineData("font/woff2", null)]
    [InlineData("application/javascript", null)]
    [InlineData("multipart/mixed", null)]
    [InlineData("", null)]
    public void A_type__is_previewed_as_it_is__converted__or_not_at_all(string mediaType, string? kind) =>
        PreviewRenderer.KindOf(mediaType).Should().Be(kind);
}
