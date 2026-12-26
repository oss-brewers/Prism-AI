using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Security.Tests;

/// <summary>
/// The upload abuse fixture set (NFR-SEC-007, threat T6, WP-9.10), sent through the upload route as an attacker would:
/// decompression bombs (by ratio, by total size, by entry count, by nesting), image bombs in every format the platform
/// accepts (by the size their headers declare), executables under a document's name, containers under another type's
/// name, too many files and too large a file; and the legitimate files beside them, which pass.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed class UploadAbuseTests(PostgresFixture server) : IAsyncLifetime
{
    private SecurityHost _host = null!;
    private Caller _owner = null!;
    private WorkspaceId _workspace;
    private string _dataset = string.Empty;

    public async ValueTask InitializeAsync()
    {
        _host = await SecurityHost.StartAsync(server, new SecurityHostOptions
        {
            // Limits small enough for fixtures of a few megabytes; the defaults are tested in the inspector's own sizes.
            Settings = new Dictionary<string, string?>
            {
                ["Prism:Rag:Knowledge:Uploads:MaxArchiveEntries"] = "500",
                ["Prism:Rag:Knowledge:Uploads:MaxArchiveExpandedBytes"] = (16L * 1024 * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Prism:Rag:Knowledge:Uploads:MaxFileBytes"] = (4L * 1024 * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture),
            },
        });
        _owner = await _host.SignUpAsync("uploader");
        _workspace = await SecurityHost.PersonalWorkspaceAsync(_owner);
        _dataset = (await KnowledgeSeeds.DatasetAsync(_owner, _workspace)).Id;
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    public static TheoryData<string> Bombs => ["ratio", "expanded", "entries", "nesting", "forged-directory"];

    [Theory]
    [MemberData(nameof(Bombs))]
    public async Task A_decompression_bomb__is_refused_before_it_is_kept(string bomb)
    {
        using var response = await UploadAsync("report.docx", Archive(bomb));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, bomb);
        (await SecurityHost.CodeOfAsync(response)).Should().Be(UploadErrorCodes.ArchiveRejected, bomb);
        await ExpectNothingKeptAsync("report.docx");
    }

    public static TheoryData<string, string> ImageBombs => new()
    {
        { "png", "huge.png" },
        { "gif", "huge.gif" },
        { "bmp", "huge.bmp" },
        { "webp", "huge.webp" },
        { "jpeg", "huge.jpg" },
        { "tiff", "huge.tif" },
    };

    [Theory]
    [MemberData(nameof(ImageBombs))]
    public async Task An_image_bomb__is_refused_by_the_size_its_header_declares(string format, string fileName)
    {
        using var response = await UploadAsync(fileName, Image(format, 60_000, 60_000));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, format);
        (await SecurityHost.CodeOfAsync(response)).Should().Be(UploadErrorCodes.ImageTooLarge, format);
        await ExpectNothingKeptAsync(fileName);
    }

    public static TheoryData<string, string> Legitimate => new()
    {
        { "document", "letter.docx" },
        { "nested", "workbook-in-a-letter.docx" },
        { "png", "small.png" },
        { "jpeg", "small.jpg" },
        { "tiff", "small.tif" },
        { "text", "notes.md" },
    };

    [Theory]
    [MemberData(nameof(Legitimate))]
    public async Task A_legitimate_file__passes(string kind, string fileName)
    {
        var content = kind switch
        {
            "document" => Archive("legitimate"),
            "nested" => Archive("legitimate-nested"),
            "text" => Encoding.UTF8.GetBytes("# Notes\n\nNothing unusual.\n"),
            _ => Image(kind, 1_200, 800),
        };

        using var response = await UploadAsync(fileName, content);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    public static TheoryData<string, string> Disguised => new()
    {
        { "windows-executable", "report.pdf" },
        { "linux-executable", "notes.txt" },
        { "script", "notes.md" },
        { "container-as-pdf", "report.pdf" },
        { "container-as-text", "report.txt" },
    };

    [Theory]
    [MemberData(nameof(Disguised))]
    public async Task A_file_whose_content_is_not_what_its_name_says__is_refused(string kind, string fileName)
    {
        byte[] content = kind switch
        {
            "windows-executable" => [.. "MZ"u8, .. new byte[510]],
            "linux-executable" => [0x7F, 0x45, 0x4C, 0x46, .. new byte[60]],
            "script" => Encoding.UTF8.GetBytes("#!/bin/sh\nrm -rf /\n"),
            _ => Archive("legitimate"),
        };

        using var response = await UploadAsync(fileName, content);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, kind);
        (await SecurityHost.CodeOfAsync(response)).Should().Be(DocumentErrorCodes.TypeNotAllowed, kind);
    }

    [Fact]
    public async Task Too_many_files_in_one_request__are_refused()
    {
        using var form = new MultipartFormDataContent();
        for (var file = 0; file < 33; file++)
        {
            form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes($"File {file}")), "files", $"file-{file}.txt");
        }

        using var response = await _owner.SendAsync(HttpMethod.Post, $"/api/v1/datasets/{_dataset}/documents?autoParse=false", form, _workspace);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SecurityHost.CodeOfAsync(response)).Should().Be(DocumentErrorCodes.TooManyFiles);
        await ExpectNothingKeptAsync("file-%");
    }

    [Fact]
    public async Task A_file_larger_than_the_limit__is_refused_as_it_streams()
    {
        using var response = await UploadAsync("large.txt", Encoding.UTF8.GetBytes(new string('a', (5 * 1024 * 1024) + 1)));

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        await ExpectNothingKeptAsync("large.txt");
    }

    [Theory]
    [InlineData("../../../etc/passwd.txt")]
    [InlineData("..\\..\\windows\\win.ini.txt")]
    [InlineData("/absolute/path.txt")]
    public async Task A_name_with_a_path__never_reaches_storage_as_a_path(string fileName)
    {
        using var response = await UploadAsync(fileName, Encoding.UTF8.GetBytes("A path in the name."));

        if (response.StatusCode == HttpStatusCode.Created)
        {
            var name = (await SecurityHost.ReadAsync<JsonElement>(response)).EnumerateArray().Single().GetProperty("name").GetString()!;
            name.Should().NotContain("/").And.NotContain("\\").And.NotStartWith("..");
            (await _host.ScalarAsync<long>("SELECT count(*) FROM blobs WHERE workspace_id = @workspace AND storage_key LIKE '%..%'", ("workspace", _workspace.Value))).Should().Be(0);
        }
        else
        {
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
    }

    private async Task<HttpResponseMessage> UploadAsync(string fileName, byte[] content)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(content), "files", fileName);
        return await _owner.SendAsync(HttpMethod.Post, $"/api/v1/datasets/{_dataset}/documents?autoParse=false", form, _workspace);
    }

    // No document of the name, or of the names a pattern matches, was kept.
    private async Task ExpectNothingKeptAsync(string namePattern) =>
        (await _host.ScalarAsync<long>("SELECT count(*) FROM documents WHERE workspace_id = @workspace AND name LIKE @name", ("workspace", _workspace.Value), ("name", namePattern)))
            .Should().Be(0, "a refused upload leaves no document");

    // A Word document: its content types and body, and what the bomb adds.
    private static byte[] Archive(string kind)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(archive, "[Content_Types].xml", Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>"));
            switch (kind)
            {
                case "ratio":
                    // 64 MiB of spaces, which deflate to some 64 KiB: a thousand to one.
                    Add(archive, "word/document.xml", Spaces(64 * 1024 * 1024));
                    break;
                case "expanded":
                    // Twenty parts of 1 MiB that compress a hundred to one each: within the ratio, past the 16 MiB in all.
                    for (var part = 0; part < 20; part++)
                    {
                        Add(archive, $"word/media/part{part}.bin", Mixed(1024 * 1024, 10 * 1024, part));
                    }

                    break;
                case "entries":
                    for (var entry = 0; entry < 600; entry++)
                    {
                        Add(archive, $"word/parts/{entry}.xml", Encoding.UTF8.GetBytes($"<p>{entry}</p>"));
                    }

                    break;
                case "nesting":
                    // Four containers deep, one past the limit of three.
                    Add(archive, "word/embeddings/one.docx", Nested(3));
                    break;
                case "forged-directory":
                    Add(archive, "word/document.xml", Spaces(48 * 1024 * 1024));
                    break;
                case "legitimate-nested":
                    Add(archive, "word/document.xml", Encoding.UTF8.GetBytes("<w:document>A letter with a workbook.</w:document>"));
                    Add(archive, "word/embeddings/workbook.xlsx", Nested(1));
                    break;
                default:
                    Add(archive, "word/document.xml", Encoding.UTF8.GetBytes("<w:document>" + string.Concat(Enumerable.Repeat("A letter of ordinary words. ", 2_000)) + "</w:document>"));
                    break;
            }
        }

        var bytes = buffer.ToArray();
        return kind == "forged-directory" ? ForgeSizes(bytes) : bytes;
    }

    // A container holding containers, the given number of levels below it.
    private static byte[] Nested(int levels)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(archive, "[Content_Types].xml", Encoding.UTF8.GetBytes("<Types/>"));
            if (levels > 1)
            {
                Add(archive, "embeddings/inner.docx", Nested(levels - 1));
            }
            else
            {
                Add(archive, "xl/workbook.xml", Encoding.UTF8.GetBytes("<workbook/>"));
            }
        }

        return buffer.ToArray();
    }

    private static void Add(ZipArchive archive, string name, byte[] content)
    {
        using var stream = archive.CreateEntry(name, CompressionLevel.SmallestSize).Open();
        stream.Write(content);
    }

    private static byte[] Spaces(int length)
    {
        var bytes = new byte[length];
        Array.Fill(bytes, (byte)' ');
        return bytes;
    }

    // Mostly zeros with a run of varied bytes, so that it compresses about length / varied to one.
    private static byte[] Mixed(int length, int varied, int seed)
    {
        var bytes = new byte[length];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes.AsSpan(0, varied));
        bytes[0] = (byte)seed;
        return bytes;
    }

    // Rewrites the sizes the directory and the local headers declare to 1 KiB, as a forged archive does: the inspector
    // counts what the entries really expand to.
    private static byte[] ForgeSizes(byte[] archive)
    {
        var bytes = (byte[])archive.Clone();
        for (var index = 0; index + 30 < bytes.Length; index++)
        {
            if (bytes[index] == 0x50 && bytes[index + 1] == 0x4B && bytes[index + 2] == 0x03 && bytes[index + 3] == 0x04)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index + 22), 1024);
            }
            else if (bytes[index] == 0x50 && bytes[index + 1] == 0x4B && bytes[index + 2] == 0x01 && bytes[index + 3] == 0x02 && index + 28 < bytes.Length)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index + 24), 1024);
            }
        }

        return bytes;
    }

    // The first bytes of an image of the given size in the given format: enough for the sniffer and the header reader.
    private static byte[] Image(string format, int width, int height)
    {
        var tail = new byte[64];
        switch (format)
        {
            case "png":
                var png = new byte[33];
                new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(png, 0);
                BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
                BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
                png[24] = 8;
                png[25] = 6;
                return [.. png, .. tail];
            case "gif":
                var gif = new byte[13];
                "GIF89a"u8.CopyTo(gif);
                BinaryPrimitives.WriteUInt16LittleEndian(gif.AsSpan(6), (ushort)Math.Min(width, ushort.MaxValue));
                BinaryPrimitives.WriteUInt16LittleEndian(gif.AsSpan(8), (ushort)Math.Min(height, ushort.MaxValue));
                return [.. gif, .. tail];
            case "bmp":
                var bmp = new byte[54];
                "BM"u8.CopyTo(bmp);
                BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(14), 40);
                BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), width);
                BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), -height);
                return [.. bmp, .. tail];
            case "webp":
                var webp = new byte[30];
                "RIFF"u8.CopyTo(webp);
                "WEBP"u8.CopyTo(webp.AsSpan(8));
                "VP8X"u8.CopyTo(webp.AsSpan(12));
                WriteUInt24(webp.AsSpan(24), width - 1);
                WriteUInt24(webp.AsSpan(27), height - 1);
                return [.. webp, .. tail];
            case "jpeg":
                // SOI, an APP0 segment, then the frame header SOF0 with the size.
                byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, .. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0, 0xFF, 0xC0, 0x00, 0x11, 8, 0, 0, 0, 0, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1];
                BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(25), (ushort)Math.Min(height, ushort.MaxValue));
                BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(27), (ushort)Math.Min(width, ushort.MaxValue));
                return [.. jpeg, .. tail];
            default:
                // A little-endian TIFF with one directory of two entries: width (256) and length (257), as longs.
                var tiff = new byte[8 + 2 + (2 * 12) + 4];
                new byte[] { 0x49, 0x49, 0x2A, 0x00 }.CopyTo(tiff, 0);
                BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4), 8);
                BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(8), 2);
                WriteTiffEntry(tiff.AsSpan(10), 256, width);
                WriteTiffEntry(tiff.AsSpan(22), 257, height);
                return [.. tiff, .. tail];
        }
    }

    private static void WriteUInt24(Span<byte> target, int value)
    {
        target[0] = (byte)value;
        target[1] = (byte)(value >> 8);
        target[2] = (byte)(value >> 16);
    }

    private static void WriteTiffEntry(Span<byte> target, ushort tag, int value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(target, tag);
        BinaryPrimitives.WriteUInt16LittleEndian(target[2..], 4);
        BinaryPrimitives.WriteUInt32LittleEndian(target[4..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(target[8..], (uint)value);
    }
}
