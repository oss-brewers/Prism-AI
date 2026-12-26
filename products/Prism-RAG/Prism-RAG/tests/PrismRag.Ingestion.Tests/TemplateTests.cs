using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Models;
using PrismRag.Testing.Models;

namespace PrismRag.Ingestion.Tests;

/// <summary>The template catalogue (FR-CHUNK-011, WP-5.8): every built-in template, with what it does, the formats it suits and an example.</summary>
[Trait("Category", "Component")]
public sealed class TemplateCatalogTests
{
    [Fact]
    public async Task The_catalogue__describes_every_template_in_order()
    {
        await using var host = await IngestionApiHost.StartAsync();
        using var owner = await host.OwnerAsync();

        var (status, body) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/catalog/templates");

        status.Should().Be(HttpStatusCode.OK, body.ToString());
        var templates = body.EnumerateArray().ToList();
        templates.Select(template => template.GetProperty("id").GetString()).Should().Equal(PrismRag.Ingestion.Pipeline.BuiltInPipelineResolver.Templates);
        templates.Should().OnlyContain(template => template.GetProperty("description").GetString()!.Length > 0 && template.GetProperty("example").GetString()!.Length > 0 && template.GetProperty("formats").GetArrayLength() > 0);
        templates.Single(template => template.GetProperty("id").GetString() == "table").GetProperty("formats").EnumerateArray().Select(format => format.GetString()).Should().Contain("xlsx");
    }
}

/// <summary>
/// The exit criterion of the template work (WP-5.8): a document of each built-in template, uploaded to a dataset of that
/// template, is parsed, chunked by the template's chunker and indexed, and ends <c>succeeded</c> with the chunks expected.
/// </summary>
[Trait("Category", "Integration")]
public sealed class TemplateEndToEndTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

    // A WAV of a second of silence: the scripted model gives its transcript.
    private static byte[] Wave()
    {
        const int rate = 1000;
        var bytes = new byte[44 + (rate * 2)];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24), rate);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), rate * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(34), 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40), rate * 2);
        return bytes;
    }

    [Fact]
    public async Task A_document_of_each_template__ingests_to_succeeded_with_the_chunks_of_its_chunker()
    {
        var completions = new PrismRag.Testing.ApiHost.ScriptedCompletions { ScriptRetrieval = false };
        completions.Features.Add(PrismRag.Ingestion.Pipeline.VisionEnhancementStep.Feature);
        completions.Chats.Enqueue(new ScriptedChatClient().Reply("A diagram of the cooling loop of the plant."));
        completions.Speech = new ScriptedSpeechToText().Reply(new Transcript("Welcome. The release is on schedule.", "en", TimeSpan.FromSeconds(1), [new TranscriptSegment(TimeSpan.Zero, TimeSpan.FromSeconds(0.4), "Welcome."), new TranscriptSegment(TimeSpan.FromSeconds(0.4), TimeSpan.FromSeconds(1), "The release is on schedule.")]));
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true, configure: completions.Configure, extra: new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Load:Enabled:7"] = "parsing.email",
            ["Prism:Rag:Plugins:Load:Enabled:8"] = "parsing.media",
        }, plugins: [typeof(PrismRag.Plugins.Parsing.Email.ParsingEmailPlugin).Assembly, typeof(PrismRag.Plugins.Parsing.Media.ParsingMediaPlugin).Assembly, .. PrismRag.Testing.ApiHost.ScriptedCompletions.Plugins]);
        using var owner = await host.OwnerAsync();

        var cases = new (string Template, string Name, byte[] Content, object? Parser, Func<List<JsonElement>, bool> Expected, string Says)[]
        {
            ("general", "article.html", await File.ReadAllBytesAsync(Fixture("article.html"), TestContext.Current.CancellationToken), null, chunks => chunks.Count >= 1 && chunks.All(chunk => chunk.GetProperty("kind").GetString() == "text"), "text chunks"),
            ("qa", "faq.csv", Text("Question,Answer\nHow do I reset my password?,Open Settings and choose Reset.\nCan I export my data?,Choose Export under Account.\n"), null, chunks => chunks.Count == 2 && chunks.All(chunk => chunk.GetProperty("kind").GetString() == "qa" && chunk.GetProperty("text").GetString()!.StartsWith("Question: ", StringComparison.Ordinal)), "a chunk per pair"),
            ("table", "people.xlsx", await File.ReadAllBytesAsync(Fixture("people.xlsx"), TestContext.Current.CancellationToken), null, chunks => chunks.Count >= 2 && chunks.All(chunk => chunk.GetProperty("kind").GetString() == "record"), "a chunk per row"),
            ("manual", "guide.docx", await File.ReadAllBytesAsync(Fixture("headings-and-lists.docx"), TestContext.Current.CancellationToken), null, chunks => chunks.Count >= 1 && chunks.All(chunk => chunk.GetProperty("headingPath").GetArrayLength() >= 1), "chunks by section"),
            ("paper", "paper.md", Text("# Sparse retrieval\n\nAda Lovelace\n\n## Abstract\n\nWe study sparse retrieval.\n\n## Method\n\nPassages are expanded.\n\n## References\n\n[1] Robertson, 2009.\n"), null, chunks => chunks.Count == 3 && chunks[0].GetProperty("text").GetString()!.Contains("We study sparse retrieval.", StringComparison.Ordinal), "the front matter, a section and the references"),
            ("book", "book.txt", Text("Contents\n\nChapter 1 Arrival 1\n\nChapter 2 Departure 7\n\nChapter 1 Arrival\n\nThe train was late.\n\nChapter 2 Departure\n\nShe left a week later.\n\nChapter 3 Return\n\nYears passed.\n"), null, chunks => chunks.Count >= 1 && chunks.All(chunk => !chunk.GetProperty("text").GetString()!.Contains("Arrival 1", StringComparison.Ordinal)) && string.Join('\n', chunks.Select(chunk => chunk.GetProperty("text").GetString())).Contains("Years passed.", StringComparison.Ordinal), "the chapters, without the contents"),
            ("laws", "law.txt", Text("Chapter 1 General\n\nArticle 1 Subject\n\nThis law protects data.\n\nArticle 2 Scope\n\nIt applies to automated processing.\n"), null, chunks => chunks.Count == 2 && chunks[1].GetProperty("text").GetString()!.StartsWith("Chapter 1 General > Article 2 Scope", StringComparison.Ordinal), "a chunk per article under its path"),
            ("presentation", "deck.pptx", await File.ReadAllBytesAsync(Fixture("poi-sample.pptx"), TestContext.Current.CancellationToken), null, chunks => chunks.Count >= 2 && chunks.All(chunk => chunk.GetProperty("kind").GetString() == "slide"), "a chunk per slide"),
            ("picture", "plant.docx", await File.ReadAllBytesAsync(Fixture("image-header-footer.docx"), TestContext.Current.CancellationToken), new { vision = new { enabled = true } }, chunks => chunks.Count == 1 && chunks[0].GetProperty("kind").GetString() == "figure" && chunks[0].GetProperty("text").GetString()!.Contains("cooling loop", StringComparison.Ordinal), "a chunk of the picture's description"),
            ("one", "report.pdf", await File.ReadAllBytesAsync(Fixture("report.pdf"), TestContext.Current.CancellationToken), null, chunks => chunks.Count == 1 && chunks[0].GetProperty("kind").GetString() == "whole", "one chunk"),
            ("audio", "meeting.wav", Wave(), null, chunks => chunks.Count == 1 && chunks[0].GetProperty("text").GetString() == "Welcome.\nThe release is on schedule.", "the transcript"),
            ("email", "note.eml", await File.ReadAllBytesAsync(Fixture("plain-text.eml"), TestContext.Current.CancellationToken), null, chunks => chunks.Count >= 2, "the headers and the body"),
        };

        var documents = new Dictionary<string, (string Dataset, string Document)>(StringComparer.Ordinal);
        foreach (var (template, name, content, parser, _, _) in cases)
        {
            var (status, dataset) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = $"Template {template}", template, parser, embeddingModel = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" });
            status.Should().Be(HttpStatusCode.Created, dataset.ToString());
            var id = dataset.GetProperty("id").GetString()!;
            documents[template] = (id, (await host.UploadFilesAsync(owner, [(name, content)], dataset: id))[name]);
        }

        foreach (var (template, _, _, _, expected, says) in cases)
        {
            var (dataset, document) = documents[template];
            var settled = await host.SettledAsync(owner, dataset: dataset);
            settled[document].GetProperty("status").GetString().Should().Be("succeeded", $"{template}: {settled[document]}");
            var (_, body) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document}/chunks?limit=100");
            var chunks = body.GetProperty("items").EnumerateArray().ToList();
            expected(chunks).Should().BeTrue($"the {template} template gives {says}: {string.Join(" | ", chunks.Select(chunk => $"{chunk.GetProperty("kind").GetString()}: {chunk.GetProperty("text").GetString()}"))}");
        }
    }
}
