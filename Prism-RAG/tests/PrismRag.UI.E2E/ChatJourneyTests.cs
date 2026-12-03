using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Playwright;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.UI.E2E;

/// <summary>
/// The API host on a port with the ingestion role and the shipped text parser, chunker and analyser, serving the built
/// web client; the chat model's answers are scripted (<see cref="ScriptedCompletions"/>), and retrieval is the product's
/// own over the documents the journey ingests.
/// </summary>
public sealed class ChatFixture : IAsyncLifetime
{
    private readonly PostgresFixture _server = new();
    private ApiTestHost? _host;
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    /// <summary>The answers of the chat model.</summary>
    public ScriptedCompletions Script { get; } = new() { ScriptRetrieval = false };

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
                Configure = Script.Configure,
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
/// Step 7 of journey J1 in a browser (product 04): create an assistant on the dataset just ingested and ask it a
/// question; see the answer stream in, hover its citation for the passage, and open the source at its page; stop an
/// answer mid-stream; regenerate the last one; with an accessibility audit of the chat page in both themes and a
/// screenshot of each.
/// </summary>
[Collection(IngestingJourneys.Name)]
public sealed class ChatJourneyTests(ChatFixture fixture) : IClassFixture<ChatFixture>
{
    private const string Email = "chat-admin@example.com";

    private static Task Expect(ILocator locator) => Assertions.Expect(locator).ToBeVisibleAsync(new() { Timeout = 30_000 });

    [Fact]
    public async Task Ask_an_assistant__see_the_streamed_answer__hover_and_open_its_citation__stop__regenerate__in_both_themes()
    {
        var cancellation = TestContext.Current.CancellationToken;
        using (var anonymous = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = fixture.Host.Address, MaxRetries = 0 }))
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Administrator" }, cancellationToken: cancellation);
        }

        using (var session = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = fixture.Host.Address, MaxRetries = 0 }))
        {
            await session.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: cancellation);
            using var instance = await session.Http.PostAsJsonAsync(new Uri("api/v1/provider-instances", UriKind.Relative), new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey }, cancellation);
            instance.EnsureSuccessStatusCode();
            foreach (var (capability, model) in new[] { ("embedding", ScriptedModelProvider.EmbeddingModel), ("chat", ScriptedModelProvider.ChatModel) })
            {
                using var set = await session.Http.PutAsJsonAsync(new Uri($"api/v1/default-models/{capability}", UriKind.Relative), new { model = $"{model}@main@{ScriptedModelProvider.ProviderId}" }, cancellation);
                set.EnsureSuccessStatusCode();
            }
        }

        var folder = Directory.CreateTempSubdirectory("prismrag-chat-");
        try
        {
            var leave = Path.Combine(folder.FullName, "leave.txt");
            await File.WriteAllTextAsync(leave, "Annual leave is twenty-five days a year.", cancellation);

            var address = fixture.Host.Address.ToString().TrimEnd('/');
            await using var context = await fixture.Browser.NewContextAsync(new BrowserNewContextOptions { BaseURL = address, Locale = "en-GB", ViewportSize = new ViewportSize { Width = 1280, Height = 900 } });
            var page = await context.NewPageAsync();
            await page.GotoAsync("/sign-in");
            await page.GetByLabel("Email address").FillAsync(Email);
            await page.GetByLabel("Password").FillAsync(ApiTestHost.Password);
            await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Welcome, Administrator" }));

            // Steps 4 and 5, which the ingestion journey checks page by page: a dataset with a parsed file.
            await page.GetByRole(AriaRole.Link, new() { Name = "Datasets" }).ClickAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Create dataset" }).ClickAsync();
            var dialog = page.GetByRole(AriaRole.Dialog);
            await dialog.GetByRole(AriaRole.Textbox, new() { Name = "Name" }).FillAsync("Staff handbook");
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Create" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Staff handbook", Level = 1 }));
            await page.GetByLabel("Choose files").SetInputFilesAsync(leave);
            var grid = page.GetByRole(AriaRole.Table, new() { Name = "Documents" });
            await Assertions.Expect(grid.GetByText("Succeeded", new() { Exact = true })).ToHaveCountAsync(1, new() { Timeout = 60_000 });

            // Step 7: an assistant on the dataset.
            await page.GetByRole(AriaRole.Link, new() { Name = "Chat" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Chat", Level = 1 }));
            await page.GetByRole(AriaRole.Button, new() { Name = "Create assistant" }).ClickAsync();
            await page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Textbox, new() { Name = "Name" }).FillAsync("Handbook helper");
            await page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Create" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Settings of Handbook helper", Level = 1 }));
            await page.GetByRole(AriaRole.Group, new() { Name = "Datasets" }).GetByRole(AriaRole.Checkbox, new() { NameRegex = new System.Text.RegularExpressions.Regex("Staff handbook") }).CheckAsync();
            await page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
            await Expect(page.GetByText("The settings are saved."));
            await Accessibility.AssertAccessibleAsync(page, "assistant settings");
            await page.GetByRole(AriaRole.Link, new() { Name = "Back to the chat" }).ClickAsync();
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Handbook helper", Level = 1 }));

            // Ask, and see the answer stream in with its citation.
            fixture.Script.AnswerStreaming("Annual leave is ", "twenty-five days a year [ID:", "1].");
            var question = page.GetByRole(AriaRole.Textbox, new() { Name = "Your question" });
            await question.FillAsync("How much annual leave do I get?");
            await question.PressAsync("Enter");
            var messages = page.GetByRole(AriaRole.Region, new() { Name = "Messages" });
            await Expect(messages.Locator("p", new() { HasTextString = "Annual leave is twenty-five days a year." }));
            var chip = messages.GetByRole(AriaRole.Button, new() { Name = "Source 1: leave.txt" });
            await Expect(chip);

            // Hover for the passage; choose it for the source, at its page. The stored answer, which has Regenerate, takes
            // the streamed one's place once the conversation is read again, so the chip is hovered once it is there.
            await Expect(messages.GetByRole(AriaRole.Button, new() { Name = "Regenerate" }));
            await chip.HoverAsync();
            var popover = page.GetByLabel("Source 1", new() { Exact = true });
            await Expect(popover);
            await Expect(popover.GetByText("Annual leave is twenty-five days a year."));
            await chip.ClickAsync();
            var viewer = page.GetByRole(AriaRole.Dialog);
            await Expect(viewer.GetByText("leave.txt"));
            await Expect(viewer.GetByLabel("The cited passage"));
            await Expect(viewer.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex("^Open the document") }));
            await Expect(viewer.GetByRole(AriaRole.Link, new() { Name = "The document's chunks" }));
            await viewer.GetByRole(AriaRole.Button, new() { Name = "Close" }).ClickAsync();
            await Assertions.Expect(viewer).ToBeHiddenAsync();
            // The modal viewer hides the page from assistive technology while it is open, and gives it back as it closes.
            await page.Mouse.MoveAsync(0, 0);
            await Assertions.Expect(page.Locator("#root")).Not.ToHaveAttributeAsync("aria-hidden", "true", new() { Timeout = 10_000 });
            await Accessibility.AssertAccessibleAsync(page, "chat");
            var light = await ScreenshotAsync(page, "chat-light.png");

            // Stop an answer mid-stream: what came so far stays, marked as stopped.
            fixture.Script.Chats.Enqueue(new PausingChatClient("The policy says "));
            await question.FillAsync("And sick leave?");
            await question.PressAsync("Enter");
            await Expect(messages.GetByText("The policy says", new() { Exact = false }).First);
            await page.GetByRole(AriaRole.Button, new() { Name = "Stop" }).ClickAsync();
            await Expect(page.GetByText("Stopped. The answer so far is not saved."));

            // Regenerate the last stored answer: it is replaced.
            fixture.Script.Answer("Annual leave is 25 days [ID:1].");
            await page.GetByRole(AriaRole.Button, new() { Name = "Regenerate" }).ClickAsync();
            await Expect(messages.Locator("p", new() { HasTextString = "Annual leave is 25 days." }));
            await Assertions.Expect(messages.Locator("p", new() { HasTextString = "Annual leave is twenty-five days a year." })).ToHaveCountAsync(0);

            // The same page in the dark theme.
            await page.GetByRole(AriaRole.Switch, new() { Name = "Dark theme" }).ClickAsync();
            await Accessibility.AssertAccessibleAsync(page, "chat in the dark theme");
            var dark = await ScreenshotAsync(page, "chat-dark.png");
            dark.Background.Should().NotBe(light.Background, "the dark theme changes the page's colours");
            Luminance(dark.Background).Should().BeLessThan(Luminance(light.Background));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// A screenshot of the page under <c>artifacts/ui</c>, kept beside the test results as the visual record of the page,
    /// and the background colour of the application as the browser computed it.
    /// </summary>
    private static async Task<(string Path, string Background)> ScreenshotAsync(IPage page, string name)
    {
        await page.WaitForFunctionAsync("() => document.getAnimations().every(animation => animation.playState !== 'running')");
        var folder = Path.Combine(SolutionRoot(), "artifacts", "ui");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        await page.ScreenshotAsync(new PageScreenshotOptions { Path = path, FullPage = true });
        var background = await page.EvaluateAsync<string>("() => getComputedStyle(document.querySelector('.fui-FluentProvider') ?? document.body).backgroundColor");
        return (path, background);
    }

    private static double Luminance(string color)
    {
        var parts = color[(color.IndexOf('(', StringComparison.Ordinal) + 1)..color.IndexOf(')', StringComparison.Ordinal)].Split(',').Take(3).Select(part => double.Parse(part.Trim(), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        return (0.2126 * parts[0]) + (0.7152 * parts[1]) + (0.0722 * parts[2]);
    }

    private static string SolutionRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The solution folder was not found above the test assembly.");
    }

    /// <summary>A chat model that streams the start of an answer and then waits until the answer is stopped.</summary>
    private sealed class PausingChatClient(string start) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The journey streams its answers.");

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, start);
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
