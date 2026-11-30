using System.Net.Http.Json;
using Microsoft.Playwright;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.UI.E2E;

/// <summary>The journeys that ingest documents, which run one after the other: each starts a host that parses files against a time limit.</summary>
[CollectionDefinition(Name)]
public sealed class IngestingJourneys
{
    public const string Name = "Ingesting journeys";
}

/// <summary>The API host on a port with the ingestion role, the shipped text parser, chunker and analyser, serving the built web client.</summary>
public sealed class RetrievalFixture : IAsyncLifetime
{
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
                    ["PrismRag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                    ["PrismRag:Plugins:Load:Enabled:3"] = "analysis.standard",
                    ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                    ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
                },
                Plugins =
                [
                    typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly,
                    typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly,
                    typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly,
                ],
            },
            TestContext.Current.CancellationToken);
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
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

/// <summary>
/// Step 6 of journey J1 in a browser: test retrieval over the dataset just ingested, see each result with its three
/// scores and its highlighted text, change a setting and see the ranking follow, read the trace, and open the chunks of
/// a result's document, with an accessibility audit of the page.
/// </summary>
[Collection(IngestingJourneys.Name)]
public sealed class RetrievalTestJourneyTests(RetrievalFixture fixture) : IClassFixture<RetrievalFixture>
{
    private const string Email = "retrieval-admin@example.com";

    private static Task Expect(ILocator locator) => Assertions.Expect(locator).ToBeVisibleAsync();

    [Fact]
    public async Task Test_retrieval_over_an_ingested_dataset__tune_it__read_the_trace__and_open_a_results_chunks()
    {
        using (var anonymous = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = fixture.Host.Address, MaxRetries = 0 }))
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Administrator" }, cancellationToken: TestContext.Current.CancellationToken);
        }

        using (var session = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = fixture.Host.Address, MaxRetries = 0 }))
        {
            await session.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
            using var instance = await session.Http.PostAsJsonAsync(new Uri("api/v1/provider-instances", UriKind.Relative), new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey }, TestContext.Current.CancellationToken);
            instance.EnsureSuccessStatusCode();
            using var defaults = await session.Http.PutAsJsonAsync(new Uri("api/v1/default-models/embedding", UriKind.Relative), new { model = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" }, TestContext.Current.CancellationToken);
            defaults.EnsureSuccessStatusCode();
        }

        var folder = Directory.CreateTempSubdirectory("prismrag-retrieval-");
        try
        {
            string[] files =
            [
                Write(folder, "leave.txt", "Annual leave is twenty-five days a year."),
                Write(folder, "travel.txt", "Travel is booked through the travel desk."),
            ];

            var address = fixture.Host.Address.ToString().TrimEnd('/');
            await using var context = await fixture.Browser.NewContextAsync(new BrowserNewContextOptions { BaseURL = address, Locale = "en-GB" });
            var page = await context.NewPageAsync();
            await page.GotoAsync("/sign-in");
            await page.GetByLabel("Email address").FillAsync(Email);
            await page.GetByLabel("Password").FillAsync(ApiTestHost.Password);
            await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Welcome, Administrator" }));

            // Steps 4 and 5, which the ingestion journey checks page by page: a dataset with two parsed files.
            await page.GetByRole(AriaRole.Link, new() { Name = "Datasets" }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Create dataset" }).ClickAsync();
            var dialog = page.GetByRole(AriaRole.Dialog);
            await dialog.GetByRole(AriaRole.Textbox, new() { Name = "Name" }).FillAsync("Staff handbook");
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Create" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Staff handbook", Level = 1 }));
            await page.GetByLabel("Choose files").SetInputFilesAsync(files);
            var grid = page.GetByRole(AriaRole.Table, new() { Name = "Documents" });
            await Assertions.Expect(grid.GetByText("Succeeded", new() { Exact = true })).ToHaveCountAsync(2, new() { Timeout = 60_000 });

            // Step 6: test retrieval.
            await page.GetByRole(AriaRole.Link, new() { Name = "Retrieval test" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Retrieval test", Level = 1 }));
            await page.GetByRole(AriaRole.Textbox, new() { Name = "Question" }).FillAsync("annual leave");
            await page.GetByRole(AriaRole.Button, new() { Name = "Search" }).ClickAsync();
            var first = page.GetByLabel("Result 1");
            await Expect(first);
            await Expect(first.GetByRole(AriaRole.Link, new() { Name = "leave.txt" }));
            await Expect(first.GetByText("Relevance", new() { Exact = false }));
            await Expect(first.Locator("mark", new() { HasTextString = "leave" }));
            await Accessibility.AssertAccessibleAsync(page, "retrieval test");

            // A threshold no chunk reaches leaves nothing; lowering it again brings the result back. The travel file shares
            // no term with the question and its vector is below the dense floor, so it is never a candidate.
            var threshold = page.GetByRole(AriaRole.Spinbutton, new() { Name = "Similarity threshold" });
            await threshold.FillAsync("1");
            await Expect(page.GetByText("No chunk passed the threshold."));
            await threshold.FillAsync("0");
            await Expect(page.GetByLabel("Result 1"));

            await page.GetByRole(AriaRole.Switch, new() { Name = "Show the trace" }).ClickAsync();
            var trace = page.GetByRole(AriaRole.Region, new() { Name = "Trace" });
            await Expect(trace);
            await Expect(trace.GetByText("Analysed query: annual leave"));
            await Expect(trace.GetByText("retrieval.recall", new() { Exact = false }));
            await Accessibility.AssertAccessibleAsync(page, "retrieval trace");

            await page.GetByLabel("Result 1").GetByRole(AriaRole.Link, new() { Name = "leave.txt" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Chunks", Level = 1 }));
            await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Chunks", Exact = true }).GetByText("Annual leave is twenty-five days a year."));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static string Write(DirectoryInfo folder, string name, string content)
    {
        var path = Path.Combine(folder.FullName, name);
        File.WriteAllText(path, content);
        return path;
    }
}
