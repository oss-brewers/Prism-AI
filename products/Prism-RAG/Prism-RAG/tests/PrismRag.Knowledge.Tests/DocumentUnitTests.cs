using System.Text;
using CsCheck;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Knowledge.Tests;

[Trait("Category", "Unit")]
public sealed class DocumentStateMachineTests
{
    private static readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.Zero));

    private static Document NewDocument()
    {
        var ids = new IdFactory(_time);
        var workspace = TenantId.New(ids);
        var blob = Blob.Create(ids.NewGuid(), workspace, new string('a', 64), 10, "text/plain", "t/x/cas/aa/a", _time.GetUtcNow());
        return Document.Create(DocumentId.New(ids), workspace, DatasetId.New(ids), blob, "notes.txt", TestSubjects.New(), _time.GetUtcNow()).Value;
    }

    public static TheoryData<int, int, bool> Pairs()
    {
        var legal = new HashSet<(DocumentStatus, DocumentStatus)>
        {
            (DocumentStatus.Pending, DocumentStatus.Queued),
            (DocumentStatus.Queued, DocumentStatus.Running),
            (DocumentStatus.Queued, DocumentStatus.Cancelled),
            (DocumentStatus.Queued, DocumentStatus.Failed),
            (DocumentStatus.Running, DocumentStatus.Succeeded),
            (DocumentStatus.Running, DocumentStatus.Failed),
            (DocumentStatus.Running, DocumentStatus.Cancelled),
            (DocumentStatus.Succeeded, DocumentStatus.Queued),
            (DocumentStatus.Failed, DocumentStatus.Queued),
            (DocumentStatus.Cancelled, DocumentStatus.Queued),
        };
        var data = new TheoryData<int, int, bool>();
        foreach (var from in Enum.GetValues<DocumentStatus>())
        {
            foreach (var to in Enum.GetValues<DocumentStatus>())
            {
                data.Add((int)from, (int)to, legal.Contains((from, to)));
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Every_transition__is_legal_or_refused_as_the_state_machine_says(int from, int to, bool legal) =>
        DocumentTransitions.IsLegal((DocumentStatus)from, (DocumentStatus)to).Should().Be(legal);

    public static TheoryData<int, int, int[]> MirrorSteps() => new()
    {
        { (int)DocumentStatus.Queued, (int)DocumentStatus.Running, [(int)DocumentStatus.Running] },
        { (int)DocumentStatus.Succeeded, (int)DocumentStatus.Running, [(int)DocumentStatus.Queued, (int)DocumentStatus.Running] },
        { (int)DocumentStatus.Queued, (int)DocumentStatus.Succeeded, [(int)DocumentStatus.Running, (int)DocumentStatus.Succeeded] },
        { (int)DocumentStatus.Failed, (int)DocumentStatus.Succeeded, [(int)DocumentStatus.Queued, (int)DocumentStatus.Running, (int)DocumentStatus.Succeeded] },
        { (int)DocumentStatus.Cancelled, (int)DocumentStatus.Failed, [(int)DocumentStatus.Queued, (int)DocumentStatus.Failed] },
        { (int)DocumentStatus.Running, (int)DocumentStatus.Queued, [(int)DocumentStatus.Queued] },
        { (int)DocumentStatus.Pending, (int)DocumentStatus.Running, [(int)DocumentStatus.Running] },
    };

    [Theory]
    [MemberData(nameof(MirrorSteps))]
    public void A_run_s_state_that_overtakes_an_earlier_one__walks_the_document_through_the_legal_states_it_missed(int from, int to, int[] steps) =>
        DocumentLifecycle.Steps((DocumentStatus)from, (DocumentStatus)to).Select(step => (int)step).Should().Equal(steps);

    [Fact]
    public void A_late_queued_state__cannot_put_back_a_running_document__and_its_run_s_end_still_lands()
    {
        var document = NewDocument();
        document.MoveTo(DocumentStatus.Queued, _time.GetUtcNow()).IsSuccess.Should().BeTrue();
        document.MoveTo(DocumentStatus.Running, _time.GetUtcNow()).IsSuccess.Should().BeTrue();
        document.MoveTo(DocumentStatus.Succeeded, _time.GetUtcNow()).IsSuccess.Should().BeTrue();

        // A rebuild: the worker's start arrives before the queued state, which then comes late.
        DocumentLifecycle.Steps(document.Status, DocumentStatus.Running).Select(step => document.MoveTo(step, _time.GetUtcNow()).IsSuccess).Should().AllSatisfy(moved => moved.Should().BeTrue());
        DocumentLifecycle.Steps(document.Status, DocumentStatus.Queued).Select(step => document.MoveTo(step, _time.GetUtcNow()).IsSuccess).Should().Equal(false);
        DocumentLifecycle.Steps(document.Status, DocumentStatus.Succeeded).Select(step => document.MoveTo(step, _time.GetUtcNow()).IsSuccess).Should().Equal(true);

        document.Status.Should().Be(DocumentStatus.Succeeded);
    }

    [Fact]
    public void Random_sequences__never_reach_an_undefined_state__and_each_change_is_recorded()
    {
        var states = Enum.GetValues<DocumentStatus>();
        Gen.Int[0, states.Length - 1].Array[1, 20].Sample(sequence =>
        {
            var document = NewDocument();
            var changes = 0;
            foreach (var next in sequence)
            {
                var before = document.Status;
                var target = states[next];
                var moved = document.MoveTo(target, _time.GetUtcNow());

                moved.IsSuccess.Should().Be(DocumentTransitions.IsLegal(before, target));
                document.Status.Should().Be(moved.IsSuccess ? target : before);
                Enum.IsDefined(document.Status).Should().BeTrue();
                changes += moved.IsSuccess ? 1 : 0;
                if (moved.IsFailure)
                {
                    moved.Error.Code.Should().Be(DocumentErrorCodes.StateInvalid);
                }
            }

            document.DomainEvents.OfType<DocumentStatusChanged>().Should().HaveCount(changes);
        });
    }

    [Fact]
    public void A_document__is_renamed_and_disabled__and_its_name_is_checked()
    {
        var document = NewDocument();

        document.Rename("  Renamed.txt ", _time.GetUtcNow()).IsSuccess.Should().BeTrue();
        document.Rename(" ", _time.GetUtcNow()).Error.Code.Should().Be(DocumentErrorCodes.Invalid);
        document.SetEnabled(false, _time.GetUtcNow());

        document.Name.Should().Be("Renamed.txt");
        document.Enabled.Should().BeFalse();
        DocumentTransitions.TryParse("SUCCEEDED", out var parsed).Should().BeTrue();
        parsed.Should().Be(DocumentStatus.Succeeded);
        DocumentTransitions.TryParse("done", out _).Should().BeFalse();
        Enum.GetValues<DocumentStatus>().Select(DocumentTransitions.Name).Should().Equal("pending", "queued", "running", "succeeded", "failed", "cancelled");
    }

    [Fact]
    public void A_generation__is_built_then_read_then_retired_and_removed__and_nothing_else()
    {
        var generation = DocumentGeneration.Begin(IdFactory.System.NewGuid(), default, default, 1, "config", "content");

        generation.MoveTo(GenerationState.Retiring).IsFailure.Should().BeTrue();
        generation.MoveTo(GenerationState.Active).IsSuccess.Should().BeTrue();
        generation.MoveTo(GenerationState.Building).IsFailure.Should().BeTrue();
        generation.MoveTo(GenerationState.Retiring).IsSuccess.Should().BeTrue();
        generation.MoveTo(GenerationState.Removed).IsSuccess.Should().BeTrue();
        generation.MoveTo(GenerationState.Active).IsFailure.Should().BeTrue();
        DocumentGeneration.Begin(IdFactory.System.NewGuid(), default, default, 2, "c", "h").MoveTo(GenerationState.Removed).IsSuccess.Should().BeTrue("a build that is abandoned is removed");
    }
}

[Trait("Category", "Unit")]
public sealed class MediaTypeSnifferTests
{
    private static byte[] Bytes(params byte[] bytes) => bytes;

    public static TheoryData<string, byte[], string> Formats() => new()
    {
        { "report.pdf", Encoding.ASCII.GetBytes("%PDF-1.7\n%..."), "application/pdf" },
        { "letter.docx", Bytes(0x50, 0x4B, 0x03, 0x04, 0x14, 0x00), "application/vnd.openxmlformats-officedocument.wordprocessingml.document" },
        { "sheet.xlsx", Bytes(0x50, 0x4B, 0x03, 0x04, 0x14, 0x00), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" },
        { "slides.pptx", Bytes(0x50, 0x4B, 0x03, 0x04, 0x14, 0x00), "application/vnd.openxmlformats-officedocument.presentationml.presentation" },
        { "old.doc", Bytes(0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00), "application/msword" },
        { "notes.txt", Encoding.UTF8.GetBytes("Plain notes, café."), "text/plain" },
        { "readme.md", Encoding.UTF8.GetBytes("# Title\n\nText."), "text/markdown" },
        { "table.csv", Encoding.UTF8.GetBytes("a,b\n1,2\n"), "text/csv" },
        { "page.html", Encoding.UTF8.GetBytes("<!doctype html><p>Hi</p>"), "text/html" },
        { "data.json", Encoding.UTF8.GetBytes("{\"a\": 1}"), "application/json" },
        { "photo.png", Bytes(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00), "image/png" },
        { "photo.jpg", Bytes(0xFF, 0xD8, 0xFF, 0xE0), "image/jpeg" },
        { "anim.gif", Encoding.ASCII.GetBytes("GIF89a......"), "image/gif" },
        { "scan.tif", Bytes(0x49, 0x49, 0x2A, 0x00, 0x08), "image/tiff" },
        { "pic.webp", Encoding.ASCII.GetBytes("RIFF....WEBPVP8 "), "image/webp" },
        { "pic.bmp", Encoding.ASCII.GetBytes("BM6......"), "image/bmp" },
        { "mail.msg", Bytes(0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00), "application/vnd.ms-outlook" },
        { "book.epub", Bytes(0x50, 0x4B, 0x03, 0x04, 0x14, 0x00), "application/epub+zip" },
        { "macro.xlsm", Bytes(0x50, 0x4B, 0x03, 0x04, 0x14, 0x00), "application/vnd.ms-excel.sheet.macroEnabled.12" },
        { "talk.wav", Encoding.ASCII.GetBytes("RIFF....WAVEfmt "), "audio/wav" },
        { "talk.mp3", Encoding.ASCII.GetBytes("ID3\u0004..."), "audio/mpeg" },
        { "frame.mp3", Bytes(0xFF, 0xFB, 0x90, 0x00), "audio/mpeg" },
        { "talk.aac", Bytes(0xFF, 0xF1, 0x50, 0x80), "audio/aac" },
        { "talk.ogg", Encoding.ASCII.GetBytes("OggS\u0000..."), "audio/ogg" },
        { "talk.flac", Encoding.ASCII.GetBytes("fLaC\u0000..."), "audio/flac" },
        { "talk.m4a", Encoding.ASCII.GetBytes("....ftypM4A "), "audio/mp4" },
        { "bmw.txt", Encoding.ASCII.GetBytes("BMW cars are made in Munich."), "text/plain" },

        // The resources and scripts of skills (WP-10.6).
        { "fill.py", Encoding.UTF8.GetBytes("import sys\nprint(sys.argv)"), "text/x-python" },
        { "check.js", Encoding.UTF8.GetBytes("console.log(1);"), "text/javascript" },
        { "module.mjs", Encoding.UTF8.GetBytes("export const a = 1;"), "text/javascript" },
        { "config.yaml", Encoding.UTF8.GetBytes("name: skill"), "application/yaml" },
        { "config.yml", Encoding.UTF8.GetBytes("name: skill"), "application/yaml" },
    };

    [Theory]
    [MemberData(nameof(Formats))]
    public void Each_supported_format__is_detected_from_its_bytes(string fileName, byte[] header, string expected) =>
        MediaTypeSniffer.Sniff(header, fileName).Should().Be(expected);

    [Fact]
    public void A_name_that_says_otherwise__gives_way_to_the_content()
    {
        MediaTypeSniffer.Sniff(Encoding.ASCII.GetBytes("%PDF-1.4"), "actually.txt").Should().Be("application/pdf");
        MediaTypeSniffer.Sniff(Encoding.UTF8.GetBytes("just text"), "fake.pdf").Should().Be("text/plain");
        MediaTypeSniffer.Sniff(Encoding.UTF8.GetBytes("just text"), "unnamed").Should().Be("text/plain");
    }

    [Theory]
    [InlineData("invoice.pdf", new byte[] { 0x4D, 0x5A, 0x90, 0x00 })]
    [InlineData("tool.docx", new byte[] { 0x7F, 0x45, 0x4C, 0x46, 0x02 })]
    [InlineData("script.txt", new byte[] { 0x23, 0x21, 0x2F, 0x62, 0x69, 0x6E })]
    [InlineData("script.py", new byte[] { 0x23, 0x21, 0x2F, 0x75, 0x73, 0x72 })]
    [InlineData("archive.pdf", new byte[] { 0x50, 0x4B, 0x03, 0x04 })]
    [InlineData("legacy.pdf", new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 })]
    [InlineData("binary.bin", new byte[] { 0x00, 0x01, 0x02, 0x03 })]
    [InlineData("film.mp4", new byte[] { 0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70, 0x69, 0x73, 0x6F, 0x6D })]
    [InlineData("broken.txt", new byte[] { 0xC3, 0x28, 0x41, 0x42, 0x43, 0x44 })]
    public void An_executable_a_mislabelled_container_or_unknown_bytes__are_refused(string fileName, byte[] header) =>
        MediaTypeSniffer.Sniff(header, fileName).Should().BeNull();

    [Fact]
    public void Text_cut_in_the_middle_of_a_character__is_still_text() =>
        MediaTypeSniffer.Sniff([.. Encoding.UTF8.GetBytes("Grüße "), 0xC3], "cut.txt").Should().Be("text/plain");
}

[Trait("Category", "Unit")]
public sealed class BlobReferenceTests
{
    private static readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.Zero));

    [Fact]
    public void References__are_added_and_released__and_the_last_release_starts_the_grace_period()
    {
        var blob = Blob.Create(IdFactory.System.NewGuid(), default, new string('b', 64), 3, "text/plain", "key", _time.GetUtcNow());
        blob.AddReference();

        blob.Release(_time.GetUtcNow()).IsSuccess.Should().BeTrue();
        blob.UnreferencedSince.Should().BeNull("one reference is left");
        blob.Release(_time.GetUtcNow()).IsSuccess.Should().BeTrue();
        blob.RefCount.Should().Be(0);
        blob.UnreferencedSince.Should().Be(_time.GetUtcNow());
        blob.AddReference();
        blob.UnreferencedSince.Should().BeNull("a reference again ends the grace period");
    }

    [Fact]
    public void Releasing_below_zero__is_refused()
    {
        var blob = Blob.Create(IdFactory.System.NewGuid(), default, new string('c', 64), 3, "text/plain", "key", _time.GetUtcNow());
        blob.Release(_time.GetUtcNow());

        blob.Release(_time.GetUtcNow()).IsFailure.Should().BeTrue();
        blob.RefCount.Should().Be(0);
    }

    [Fact]
    public void The_hashing_stream__hashes_counts_and_stops_past_its_limit()
    {
        var content = Encoding.UTF8.GetBytes("hello world");
        using var stream = new HashingStream(new MemoryStream(content), limit: 64);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);

        stream.BytesRead.Should().Be(content.Length);
        Convert.ToHexStringLower(stream.Hash()).Should().Be(ContentHash.OfBytes(content).ToHex());
        using var limited = new HashingStream(new MemoryStream(new byte[100]), limit: 10);
        var reading = () => limited.CopyTo(Stream.Null);
        reading.Should().Throw<Microsoft.AspNetCore.Http.BadHttpRequestException>().Which.StatusCode.Should().Be(413);
        stream.CanSeek.Should().BeFalse();
        var seeking = () => stream.Seek(0, SeekOrigin.Begin);
        seeking.Should().Throw<NotSupportedException>();
    }
}
