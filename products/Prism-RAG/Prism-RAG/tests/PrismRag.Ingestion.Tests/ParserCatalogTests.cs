using System.Net;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Infrastructure.Documents;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// The parser catalogue (FR-PARSE-014, WP-5.6): a parser whose service is not configured, or that calls a kind of model the
/// workspace has no default for, is listed as unavailable with the reason, and the selection does not choose it.
/// </summary>
[Trait("Category", "Component")]
public sealed class ParserCatalogTests
{
    [Fact]
    public async Task An_unavailable_back_end__is_listed_with_its_reason_and_not_selectable()
    {
        await using var host = await IngestionApiHost.StartAsync(realPipeline: true, extra: new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Load:Enabled:7"] = "parsing.document-intelligence",
            ["Prism:Rag:Plugins:Load:Enabled:8"] = "parsing.vision",
        }, plugins: [typeof(PrismRag.Plugins.Parsing.DocumentIntelligence.DocumentIntelligencePlugin).Assembly, typeof(PrismRag.Plugins.Parsing.Vision.VisionParsingPlugin).Assembly]);
        using var owner = await host.OwnerAsync();

        var (status, body) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/catalog/parsers");

        status.Should().Be(HttpStatusCode.OK, body.ToString());
        var parsers = body.EnumerateArray().ToDictionary(parser => parser.GetProperty("id").GetString()!, parser => parser);
        parsers["text.plain"].GetProperty("available").GetBoolean().Should().BeTrue();
        parsers["document-intelligence.layout"].GetProperty("available").GetBoolean().Should().BeFalse();
        parsers["document-intelligence.layout"].GetProperty("reason").GetString().Should().Contain("Endpoint");
        parsers["document-intelligence.layout"].GetProperty("isolation").GetString().Should().Be("remote");
        parsers["vision.pdf"].GetProperty("available").GetBoolean().Should().BeFalse();
        parsers["vision.pdf"].GetProperty("reason").GetString().Should().Contain("no default vision model");
        parsers["vision.pdf"].GetProperty("requiredModels").EnumerateArray().Select(model => model.GetString()).Should().Equal("vision");
        parsers["vision.pdf"].GetProperty("optionsSchema").GetProperty("properties").TryGetProperty("dpi", out _).Should().BeTrue();
    }

    [Fact]
    public void The_selection__passes_over_a_parser_that_says_it_is_unavailable()
    {
        var unconfigured = new PrismRag.Plugins.Parsing.DocumentIntelligence.DocumentIntelligenceParser(new NoClients(), new PrismRag.Plugins.Parsing.DocumentIntelligence.DocumentIntelligenceOptions(), TimeProvider.System);
        var fallback = new PrismRag.Plugins.Parsing.Pdf.PdfTextParser();
        var registry = new ParserRegistry([unconfigured, fallback]);
        var file = new SourceFileInfo("a.pdf", "pdf", 10);

        registry.IsAvailable(unconfigured.Descriptor.Id).Should().BeFalse();
        registry.Catalog().Single(entry => entry.Descriptor.Id == unconfigured.Descriptor.Id).Reason.Should().Contain("Endpoint");
        new ParserSelector(registry).Select(file, new ParserOptions(), new ParserChoice(unconfigured.Descriptor.Id)).Should().BeSameAs(fallback);
    }

    private sealed class NoClients : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("No call is made.");
    }
}

/// <summary>
/// The done-when of WP-5.6: an alternative parser chosen in the dataset's parser settings (<c>parserId</c>) reads the
/// dataset's files and returns the common model, here the remote parsing service in the docling-serve protocol.
/// </summary>
[Trait("Category", "Integration")]
public sealed class AlternativeParserEndToEndTests
{
    [Fact]
    public async Task A_dataset_that_names_the_remote_parser__has_its_files_read_by_the_service()
    {
        var service = new FixedDocling("# Remote report\n\nThe service read this file.");
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true, extra: new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Load:Enabled:7"] = "parsing.docling",
            ["Prism:Rag:Plugins:Catalogue:parsing.docling:Endpoint"] = "https://docling.test/",
            ["Prism:Rag:Plugins:Catalogue:parsing.docling:PollInterval"] = "00:00:00.010",
        }, configure: builder => builder.Services.AddHttpClient(PrismRag.Plugins.Parsing.Docling.RemoteParser.ClientName).ConfigurePrimaryHttpMessageHandler(() => service), plugins: [typeof(PrismRag.Plugins.Parsing.Docling.DoclingPlugin).Assembly]);
        using var owner = await host.OwnerAsync();
        using (var read = await owner.Http.GetAsync(new Uri($"api/v1/datasets/{host.Dataset}", UriKind.Relative), TestContext.Current.CancellationToken))
        {
            using var patch = new HttpRequestMessage(HttpMethod.Patch, new Uri($"api/v1/datasets/{host.Dataset}", UriKind.Relative)) { Content = System.Net.Http.Json.JsonContent.Create(new { parser = new { parserId = "docling.remote" } }) };
            patch.Headers.IfMatch.Add(read.Headers.ETag!);
            using var patched = await owner.Http.SendAsync(patch, TestContext.Current.CancellationToken);
            patched.StatusCode.Should().Be(HttpStatusCode.OK, await patched.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        var uploaded = await host.UploadFilesAsync(owner, [("report.pdf", await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "report.pdf"), TestContext.Current.CancellationToken))]);
        var settled = await host.SettledAsync(owner);
        var document = uploaded["report.pdf"];

        settled[document].GetProperty("status").GetString().Should().Be("succeeded", settled[document].ToString());
        var (_, chunks) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{host.Dataset}/documents/{document}/chunks");
        chunks.GetProperty("items").EnumerateArray().Select(chunk => chunk.GetProperty("text").GetString()).Should().Contain(text => text!.Contains("The service read this file.", StringComparison.Ordinal));
        service.Converted.Should().Be(1);
    }

    // docling-serve as it answers: the task accepted, done at the first poll, and its Markdown the one given.
    private sealed class FixedDocling(string markdown) : HttpMessageHandler
    {
        private int _converted;

        public int Converted => Volatile.Read(ref _converted);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = path switch
            {
                "/v1/convert/file/async" => Count("""{"task_id":"t1","task_status":"pending"}"""),
                "/v1/status/poll/t1" => """{"task_status":"success"}""",
                "/v1/result/t1" => System.Text.Json.JsonSerializer.Serialize(new { document = new { md_content = markdown } }),
                _ => null,
            };
            return Task.FromResult(body is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") });
        }

        private string Count(string body)
        {
            Interlocked.Increment(ref _converted);
            return body;
        }
    }
}
