using System.Text;
using DocumentFormat.OpenXml.Packaging;
using PrismRag.LoadTests.Harness;
using UglyToad.PdfPig;

namespace PrismRag.LoadTests.HarnessTests;

[Trait("Category", "Unit")]
public sealed class ReferenceCorpusTests
{
    private static readonly ReferenceCorpusSpec _small = new("small", Workspaces: 2, DocumentsPerWorkspace: 10, ChunksPerDocument: 6);

    [Fact]
    public void The_reference_corpus__is_10_000_documents_of_2_million_chunks_in_one_workspace_with_1_024_dimensions()
    {
        var spec = ReferenceCorpusSpec.Reference;

        spec.Workspaces.Should().Be(1);
        spec.Documents.Should().Be(10_000);
        spec.Chunks.Should().Be(2_000_000);
        spec.Dimensions.Should().Be(1_024);
    }

    [Fact]
    public void The_multi_tenant_variant__is_50_workspaces_of_40_000_chunks_each()
    {
        var spec = ReferenceCorpusSpec.MultiTenant;

        spec.Workspaces.Should().Be(50);
        (spec.DocumentsPerWorkspace * spec.ChunksPerDocument).Should().Be(40_000);
    }

    [Fact]
    public void A_scaled_variant__keeps_the_shape_and_divides_the_size()
    {
        var scaled = ReferenceCorpusSpec.Reference.Scaled(documents: 100, chunksPerDocument: 20);

        scaled.Name.Should().Be("reference-100x20");
        scaled.Documents.Should().Be(100);
        scaled.Chunks.Should().Be(2_000);
        scaled.Dimensions.Should().Be(1_024);
        scaled.Seed.Should().Be(ReferenceCorpusSpec.Reference.Seed);
    }

    [Fact]
    public void The_same_seed__writes_the_same_documents()
    {
        var first = ReferenceCorpus.Generate(_small).ToList();
        var second = ReferenceCorpus.Generate(_small).ToList();

        first.Select(document => (document.FileName, document.Code, document.Sections, document.Pages)).Should().Equal(second.Select(document => (document.FileName, document.Code, document.Sections, document.Pages)));

        // The PDF and Office writers stamp their files with the time; the text is the same.
        first.Zip(second).Where(pair => pair.First.FileName.EndsWith(".md", StringComparison.Ordinal) || pair.First.FileName.EndsWith(".html", StringComparison.Ordinal) || pair.First.FileName.EndsWith(".txt", StringComparison.Ordinal))
            .Should().HaveCount(12).And.AllSatisfy(pair => pair.First.Content.Should().Equal(pair.Second.Content));
        first.Zip(second).Where(pair => pair.First.FileName.EndsWith(".pdf", StringComparison.Ordinal))
            .Should().AllSatisfy(pair => PdfText(pair.First.Content).Should().Be(PdfText(pair.Second.Content)));
    }

    [Fact]
    public void A_corpus__mixes_pdf_office_html_markdown_and_text__spread_over_its_workspaces()
    {
        var documents = ReferenceCorpus.Generate(_small).ToList();

        documents.Should().HaveCount(20);
        documents.Select(document => Path.GetExtension(document.FileName)).Distinct().Should().BeEquivalentTo([".pdf", ".docx", ".html", ".md", ".txt"]);
        documents.GroupBy(document => document.Workspace).Select(group => group.Count()).Should().Equal(10, 10);
        documents.Select(document => document.FileName).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void A_document__has_one_section_a_chunk__each_naming_its_code()
    {
        var markdown = ReferenceCorpus.Generate(_small).First(document => document.FileName.EndsWith(".md", StringComparison.Ordinal));
        var text = Encoding.UTF8.GetString(markdown.Content);

        markdown.Sections.Should().Be(6);
        text.Split("\n## ").Length.Should().Be(7, "a title and six sections");
        CountOf(text, markdown.Code).Should().BeGreaterThanOrEqualTo(6);
    }

    [Fact]
    public void A_pdf__has_a_page_a_section__and_its_text_is_readable()
    {
        var pdf = ReferenceCorpus.Generate(_small).First(document => document.FileName.EndsWith(".pdf", StringComparison.Ordinal));

        using var read = PdfDocument.Open(pdf.Content);
        read.NumberOfPages.Should().Be(6);
        pdf.Pages.Should().Be(6);
        read.GetPage(1).Text.Should().Contain(pdf.Code);
    }

    [Fact]
    public void A_docx__opens_and_holds_its_sections()
    {
        var docx = ReferenceCorpus.Generate(_small).First(document => document.FileName.EndsWith(".docx", StringComparison.Ordinal));

        using var stream = new MemoryStream(docx.Content);
        using var word = WordprocessingDocument.Open(stream, false);
        word.MainDocumentPart!.Document!.Body!.InnerText.Should().Contain(docx.Code);
    }

    [Fact]
    public void Questions__name_a_code_of_a_document_of_the_workspace()
    {
        var documents = ReferenceCorpus.Generate(_small).ToList();
        var questions = ReferenceCorpus.Questions(_small, 50).ToList();

        questions.Should().HaveCount(50);
        questions.Should().AllSatisfy(question => documents.Should().Contain(document => document.Workspace == question.Workspace && question.Text.Contains(document.Code, StringComparison.Ordinal)));
        questions.Select(question => question.Text).Distinct().Count().Should().BeGreaterThan(10);
    }

    [Fact]
    public void Words__follow_a_long_tail_as_text_does__so_that_a_question_s_words_are_in_few_documents()
    {
        var spec = new ReferenceCorpusSpec("tail", Workspaces: 1, DocumentsPerWorkspace: 100, ChunksPerDocument: 4);
        var texts = ReferenceCorpus.Generate(spec).Where(document => !document.FileName.EndsWith(".pdf", StringComparison.Ordinal) && !document.FileName.EndsWith(".docx", StringComparison.Ordinal))
            .Select(document => Encoding.UTF8.GetString(document.Content)).ToList();
        var questions = ReferenceCorpus.Questions(spec, 40).ToList();

        // A function word is in every document; a question's own words are rare, as a person's question about a document's content is.
        texts.Should().AllSatisfy(text => text.Should().Contain(" the "));
        foreach (var question in questions)
        {
            var words = question.Text.TrimEnd('?').Split(' ')[^2..];
            foreach (var word in words)
            {
                texts.Count(text => text.Contains($" {word} ", StringComparison.Ordinal)).Should().BeLessThan(texts.Count / 5, $"'{word}' of '{question.Text}' is not common");
            }
        }

        ReferenceCorpus.VocabularySize.Should().BeGreaterThanOrEqualTo(10_000);
    }

    [Fact]
    public void A_question_s_words__are_in_the_document_it_names()
    {
        var documents = ReferenceCorpus.Generate(_small).Where(document => document.FileName.EndsWith(".md", StringComparison.Ordinal)).ToDictionary(document => document.Code);
        var questions = ReferenceCorpus.Questions(_small, 200).Where(question => documents.Keys.Any(code => question.Text.Contains(code, StringComparison.Ordinal))).ToList();

        questions.Should().NotBeEmpty();
        foreach (var question in questions)
        {
            var document = documents.Values.Single(candidate => question.Text.Contains(candidate.Code, StringComparison.Ordinal));
            var text = Encoding.UTF8.GetString(document.Content);
            question.Text.TrimEnd('?').Split(' ')[^2..].Should().AllSatisfy(word => text.Should().Contain(word));
        }
    }

    [Fact]
    public void Text_pdfs_alone__for_the_ingestion_throughput__have_the_pages_asked_for()
    {
        var pdfs = ReferenceCorpus.TextPdfs(count: 3, pages: 5, seed: 7).ToList();

        pdfs.Should().HaveCount(3);
        pdfs.Should().AllSatisfy(pdf => pdf.Pages.Should().Be(5));
        pdfs.Should().AllSatisfy(pdf => pdf.FileName.Should().EndWith(".pdf"));
    }

    private static string PdfText(byte[] content)
    {
        using var read = PdfDocument.Open(content);
        return string.Concat(read.GetPages().Select(page => page.Text));
    }

    private static int CountOf(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
