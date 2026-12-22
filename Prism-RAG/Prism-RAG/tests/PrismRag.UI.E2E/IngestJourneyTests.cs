using System.Net.Http.Json;
using Microsoft.Playwright;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.UI.E2E;

/// <summary>The API host on a port with the ingestion role and the shipped text parsers and chunkers, serving the built web client.</summary>
public sealed class IngestFixture : IAsyncLifetime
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
                    ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                    ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
                },
                Plugins = [typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly, typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly],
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
/// Steps 4 and 5 of journey J1 in a browser: create a dataset, add five files, watch them be parsed to the end on the
/// progress stream, and open the chunks of one, with an accessibility audit of each page.
/// </summary>
[Collection(IngestingJourneys.Name)]
public sealed class IngestJourneyTests(IngestFixture fixture) : IClassFixture<IngestFixture>
{
    private const string Email = "ingest-admin@example.com";

    private static Task Expect(ILocator locator) => Assertions.Expect(locator).ToBeVisibleAsync();

    [Fact]
    public async Task Create_a_dataset_add_five_files_watch_them_finish_and_open_the_chunks()
    {
        // The administrator and the workspace's embedding model, set up through the API: the browser journey of the
        // model providers covers those pages.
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

        var folder = Directory.CreateTempSubdirectory("prismrag-ingest-");
        try
        {
            string[] files =
            [
                Write(folder, "leave.txt", "Annual leave is twenty-five days a year."),
                Write(folder, "travel.txt", "Travel is booked through the travel desk."),
                Write(folder, "guide.md", "# Onboarding\n\nYour first week starts with a tour of the office."),
                Write(folder, "prices.csv", "item,price\ncoffee,1.20\ntea,1.00\n"),
                Write(folder, "safety.txt", "Fire exits are marked in green on every floor."),
            ];

            var address = fixture.Host.Address.ToString().TrimEnd('/');
            await using var context = await fixture.Browser.NewContextAsync(new BrowserNewContextOptions { BaseURL = address, Locale = "en-GB" });
            var page = await context.NewPageAsync();
            await page.GotoAsync("/sign-in");
            await page.GetByLabel("Email address").FillAsync(Email);
            await page.GetByLabel("Password").FillAsync(ApiTestHost.Password);
            await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Welcome, Administrator" }));

            // Step 4: create the dataset.
            await page.GetByRole(AriaRole.Link, new() { Name = "Datasets" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Datasets", Level = 1 }));
            await Expect(page.GetByText("There are no datasets in this workspace yet."));
            await Accessibility.AssertAccessibleAsync(page, "datasets");
            await page.GetByRole(AriaRole.Button, new() { Name = "Create dataset" }).ClickAsync();
            var dialog = page.GetByRole(AriaRole.Dialog);
            await Expect(dialog);
            await Accessibility.AssertAccessibleAsync(page, "create dataset");
            await dialog.GetByRole(AriaRole.Textbox, new() { Name = "Name" }).FillAsync("Staff handbook");
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Create" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Staff handbook", Level = 1 }));

            // Step 5: add the files and watch them be parsed to the end.
            await page.GetByLabel("Choose files").SetInputFilesAsync(files);
            var grid = page.GetByRole(AriaRole.Table, new() { Name = "Documents" });
            // Within three minutes, as the other journeys wait for a parse: two at a time, five files took longer than a
            // minute on a loaded machine (D-R1-17).
            await Assertions.Expect(grid.GetByText("Succeeded", new() { Exact = true })).ToHaveCountAsync(5, new() { Timeout = 180_000 });
            await Accessibility.AssertAccessibleAsync(page, "documents");

            await grid.GetByRole(AriaRole.Link, new() { Name = "leave.txt" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Chunks of leave.txt", Level = 1 }));
            await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Chunks", Exact = true }).GetByText("Annual leave is twenty-five days a year."));
            await Accessibility.AssertAccessibleAsync(page, "chunks");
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
