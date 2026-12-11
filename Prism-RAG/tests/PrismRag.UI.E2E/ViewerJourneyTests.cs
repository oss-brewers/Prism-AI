using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.UI.E2E;

/// <summary>The API host on a port with the ingestion role, the text and PDF parsers, the chunkers and the analyser, serving the built web client.</summary>
public sealed class ViewerFixture : IAsyncLifetime
{
    public const string Email = "viewer-admin@example.com";

    private readonly PostgresFixture _server = new();
    private ApiTestHost? _host;
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public IBrowser Browser => _browser ?? throw new InvalidOperationException("The browser was not started.");

    public async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        _host = await ApiTestHost.StartAsync(
            _server,
            new ApiTestHostOptions
            {
                OnPort = true,
                WebRoot = ShellFixture.WebRoot(),
                Settings = new Dictionary<string, string?>
                {
                    ["PrismRag:Host:Roles"] = "ingestion",
                    ["PrismRag:Jobs:Queues:ingestion:Concurrency"] = "2",
                    ["PrismRag:Plugins:Load:Enabled:1"] = "parsing.text",
                    ["PrismRag:Plugins:Load:Enabled:2"] = "parsing.pdf",
                    ["PrismRag:Plugins:Load:Enabled:3"] = "chunking.builtin",
                    ["PrismRag:Plugins:Load:Enabled:4"] = "analysis.standard",
                    ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                    ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
                },
                Plugins =
                [
                    typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly,
                    typeof(PrismRag.Plugins.Parsing.Pdf.ParsingPdfPlugin).Assembly,
                    typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly,
                    typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly,
                ],
            },
            TestContext.Current.CancellationToken);
        using (var anonymous = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, MaxRetries = 0 }))
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Administrator" }, cancellationToken: TestContext.Current.CancellationToken);
        }

        using var session = await SessionAsync();
        using var instance = await session.Http.PostAsJsonAsync(new Uri("api/v1/provider-instances", UriKind.Relative), new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey }, TestContext.Current.CancellationToken);
        instance.EnsureSuccessStatusCode();
        using var defaults = await session.Http.PutAsJsonAsync(new Uri("api/v1/default-models/embedding", UriKind.Relative), new { model = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" }, TestContext.Current.CancellationToken);
        defaults.EnsureSuccessStatusCode();
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
    }

    /// <summary>A signed-in client of the administrator.</summary>
    public async Task<PrismRagClient> SessionAsync()
    {
        var session = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, MaxRetries = 0 });
        await session.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
        return session;
    }

    /// <summary>A dataset with one file, parsed to the end, by its ids.</summary>
    public async Task<(string Dataset, string Document)> ParsedAsync(string name, string fileName, byte[] content)
    {
        using var session = await SessionAsync();
        using var created = await session.Http.PostAsJsonAsync(new Uri("api/v1/datasets", UriKind.Relative), new { name }, TestContext.Current.CancellationToken);
        created.EnsureSuccessStatusCode();
        var dataset = (await created.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("id").GetString()!;
        using var body = new MultipartFormDataContent { { new ByteArrayContent(content), "files", fileName } };
        using var uploaded = await session.Http.PostAsync(new Uri($"api/v1/datasets/{dataset}/documents?autoParse=true", UriKind.Relative), body, TestContext.Current.CancellationToken);
        uploaded.EnsureSuccessStatusCode();
        var document = (await uploaded.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).EnumerateArray().Single().GetProperty("id").GetString()!;
        await GenerationAsync(session, dataset, document, 1);
        return (dataset, document);
    }

    /// <summary>Waits until the document's parse has reached the generation given and ended.</summary>
    public static async Task GenerationAsync(PrismRagClient session, string dataset, string document, int generation)
    {
        ArgumentNullException.ThrowIfNull(session);
        var until = TimeProvider.System.GetUtcNow() + TimeSpan.FromMinutes(3);
        while (true)
        {
            var shown = await session.Http.GetFromJsonAsync<JsonElement>(new Uri($"api/v1/datasets/{dataset}/documents/{document}", UriKind.Relative), TestContext.Current.CancellationToken);
            if (shown.GetProperty("activeGeneration").GetInt32() >= generation && shown.GetProperty("status").GetString() is "succeeded")
            {
                return;
            }

            if (shown.GetProperty("status").GetString() is "failed" || TimeProvider.System.GetUtcNow() > until)
            {
                throw new InvalidOperationException($"The document did not reach generation {generation}: {shown}");
            }

            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>A page signed in as the administrator.</summary>
    public async Task<(IBrowserContext Context, IPage Page)> SignedInPageAsync()
    {
        var context = await Browser.NewContextAsync(new BrowserNewContextOptions { BaseURL = Host.Address.ToString().TrimEnd('/'), Locale = "en-GB" });
        var page = await context.NewPageAsync();
        await page.GotoAsync("/sign-in");
        await page.GetByLabel("Email address").FillAsync(Email);
        await page.GetByLabel("Password").FillAsync(ApiTestHost.Password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Welcome, Administrator" })).ToBeVisibleAsync();
        return (context, page);
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser is not null)
        {
            await _browser.DisposeAsync();
        }

        _playwright?.Dispose();
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _server.DisposeAsync();
    }
}

/// <summary>A PDF of pages of text, written by hand: one font, and a content stream a page.</summary>
internal static class PdfFixture
{
    public static byte[] Pages(int count)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Count {count} /Kids [{string.Join(' ', Enumerable.Range(0, count).Select(index => $"{4 + (index * 2)} 0 R"))}] >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        for (var index = 0; index < count; index++)
        {
            var text = string.Create(CultureInfo.InvariantCulture, $"BT /F1 14 Tf 72 720 Td (Section {index + 1}: the report of page {index + 1} covers item {index + 1}.) Tj ET");
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + (index * 2)} 0 R >>");
            objects.Add(string.Create(CultureInfo.InvariantCulture, $"<< /Length {Encoding.ASCII.GetByteCount(text)} >>\nstream\n{text}\nendstream"));
        }

        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var index = 0; index < objects.Count; index++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(pdf.ToString()));
            pdf.Append(CultureInfo.InvariantCulture, $"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }

        var xref = Encoding.ASCII.GetByteCount(pdf.ToString());
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}

/// <summary>
/// Journey J2 in a browser, with the parsers this host has: a report's chunks are inspected beside its parsed output, a
/// chunk is edited by hand, the dataset's chunking is changed and applied to the document after the warning of what that
/// drops, and the document's new chunks replace the old ones, with an accessibility audit of each page.
/// </summary>
[Collection(IngestingJourneys.Name)]
public sealed class JourneyJ2Tests(ViewerFixture fixture) : IClassFixture<ViewerFixture>
{
    private static Task Expect(ILocator locator) => Assertions.Expect(locator).ToBeVisibleAsync();

    [Fact]
    public async Task Inspect_the_parsed_output__edit_a_chunk__change_the_chunking__and_parse_the_report_again()
    {
        var report = "# Quarterly report\n\nRevenue grew in every region.\n\n## Costs\n\nCosts fell by a tenth.\n";
        var (dataset, document) = await fixture.ParsedAsync("Quarterly reports", "report.md", Encoding.UTF8.GetBytes(report));
        var (context, page) = await fixture.SignedInPageAsync();
        await using (context)
        {
            await page.GotoAsync($"/datasets/{dataset}/documents/{document}/chunks");
            var chunks = page.GetByRole(AriaRole.Region, new() { Name = "Chunks", Exact = true });
            await Expect(chunks.GetByText("Revenue grew in every region.", new() { Exact = false }));
            await Accessibility.AssertAccessibleAsync(page, "chunk viewer");

            // The parsed output shows the blocks the chunks were made from.
            await page.GetByRole(AriaRole.Tab, new() { Name = "Parsed output" }).ClickAsync();
            var parsed = page.GetByRole(AriaRole.Region, new() { Name = "Parsed output" });
            await Expect(parsed.GetByText("Heading").First);
            await Expect(parsed.GetByText("Costs fell by a tenth."));
            await Accessibility.AssertAccessibleAsync(page, "parsed output");

            // A chunk is edited by hand, and says so.
            await page.GetByRole(AriaRole.Tab, new() { Name = "Chunks" }).ClickAsync();
            await chunks.GetByRole(AriaRole.Article).First.GetByRole(AriaRole.Button, new() { Name = "Edit" }).ClickAsync();
            var dialog = page.GetByRole(AriaRole.Dialog);
            await dialog.GetByRole(AriaRole.Textbox, new() { Name = "Text" }).FillAsync("Revenue grew in every region, by hand.");
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
            await Expect(chunks.GetByText("Changed by hand").First);

            // The chunking changes, and applying it warns of the manual change it drops.
            await page.GotoAsync($"/datasets/{dataset}/settings");
            await page.GetByRole(AriaRole.Tab, new() { Name = "Chunker" }).ClickAsync();
            await page.GetByRole(AriaRole.Spinbutton, new() { Name = "Chunk size (tokens)" }).FillAsync("128");
            await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
            await Expect(page.GetByText("The settings are saved."));
            await Accessibility.AssertAccessibleAsync(page, "settings");
            await page.GetByRole(AriaRole.Button, new() { Name = "Apply to existing documents" }).ClickAsync();
            var confirm = page.GetByRole(AriaRole.Dialog);
            await Expect(confirm.GetByText("drops the manual changes to 1 chunks in 1 documents", new() { Exact = false }));
            await confirm.GetByRole(AriaRole.Button, new() { Name = "Apply to existing documents" }).ClickAsync();
            using (var session = await fixture.SessionAsync())
            {
                await ViewerFixture.GenerationAsync(session, dataset, document, 2);
            }

            // The new chunks take the old ones' place, and the change by hand is gone with them.
            await page.GotoAsync($"/datasets/{dataset}/documents/{document}/chunks");
            await Expect(chunks.GetByText("Revenue grew in every region.", new() { Exact = false }));
            await Assertions.Expect(chunks.GetByText("Changed by hand")).ToHaveCountAsync(0);
            await page.GotoAsync($"/datasets/{dataset}/metadata");
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Metadata", Level = 1 }));
            await Accessibility.AssertAccessibleAsync(page, "metadata");
        }
    }
}

/// <summary>
/// NFR-PERF-022 in a browser: a 500-page PDF opens in the chunk viewer with its first page and its chunks within two
/// seconds. The time is the median of five openings after one that warms the browser and the host up, so that a moment
/// when another process holds the machine does not decide it (D-R1-16).
/// </summary>
[Collection(IngestingJourneys.Name)]
public sealed class ViewerPerformanceTests(ViewerFixture fixture) : IClassFixture<ViewerFixture>
{
    /// <summary>The openings measured after the first.</summary>
    private const int Measured = 5;

    [Fact]
    public async Task A_500_page_pdf__shows_its_first_page_and_its_chunk_list_within_two_seconds()
    {
        var (dataset, document) = await fixture.ParsedAsync("Long reports", "long-report.pdf", PdfFixture.Pages(500));
        var (context, page) = await fixture.SignedInPageAsync();
        await using (context)
        {
            var times = new List<TimeSpan>();
            for (var opening = 0; opening <= Measured; opening++)
            {
                // The application is loaded first, so that the time is the viewer's, as when a person opens a document.
                await page.GotoAsync($"/datasets/{dataset}");
                var link = page.GetByRole(AriaRole.Link, new() { Name = "long-report.pdf" });
                await Assertions.Expect(link).ToBeVisibleAsync();

                var clock = Stopwatch.StartNew();
                await link.ClickAsync();
                await Assertions.Expect(page.GetByRole(AriaRole.Region, new() { Name = "Page 1", Exact = true })).ToBeVisibleAsync();
                await Assertions.Expect(page.GetByRole(AriaRole.Region, new() { Name = "Chunks", Exact = true }).GetByRole(AriaRole.Article).First).ToBeVisibleAsync();
                clock.Stop();
                if (opening > 0)
                {
                    times.Add(clock.Elapsed);
                }
            }

            var median = times.Order().ElementAt(Measured / 2);
            median.Should().BeLessThan(TimeSpan.FromSeconds(2), "NFR-PERF-022 asks for the first page and the chunk list within two seconds (the openings took {0})", string.Join(", ", times.Select(time => string.Create(CultureInfo.InvariantCulture, $"{time.TotalSeconds:0.00} s"))));
            (await page.GetByRole(AriaRole.Document, new() { Name = "Source document" }).GetAttributeAsync("data-pages")).Should().Be("500");
            (await page.GetByRole(AriaRole.Region, new() { NameRegex = new System.Text.RegularExpressions.Regex("^Page \\d+$") }).CountAsync()).Should().BeLessThan(10, "pages are rendered only near the viewport");
        }
    }
}
