using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Plugins.Nodes;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.UI.E2E;

/// <summary>
/// The classes that visit the top 20 screens (WP-9.11) share one host and run one after another: one of them changes the
/// administrator's language.
/// </summary>
[CollectionDefinition(Name)]
public sealed class ScreenTours : ICollectionFixture<ScreensFixture>
{
    public const string Name = "Screen tours";
}

/// <summary>
/// The API host on a port serving the built web client, with the ingestion role, the shipped text parser, chunker and
/// analyser, the canvas's node types and scripted model answers; and what the top 20 screens show: a dataset with a parsed
/// document, an assistant on it that is public, and a published agent that is public, each with an embed token.
/// </summary>
public sealed class ScreensFixture : IAsyncLifetime
{
    public const string Email = "screens-admin@example.com";
    public const string DisplayName = "Administrator";
    public const string DatasetName = "Staff handbook";
    public const string FileName = "leave.txt";
    public const string FileText = "Annual leave is twenty-five days a year.";
    public const string AssistantName = "Handbook helper";
    public const string AgentName = "Opening hours";

    private readonly PostgresFixture _server = new();
    private ApiTestHost? _host;
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    /// <summary>The answers of the chat model.</summary>
    public ScriptedCompletions Script { get; } = new() { ScriptRetrieval = false };

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public IPlaywright Playwright => _playwright ?? throw new InvalidOperationException("The host was not started.");

    public IBrowser Browser => _browser ?? throw new InvalidOperationException("The browser was not started.");

    public string Address => Host.Address.ToString().TrimEnd('/');

    public string Dataset { get; private set; } = string.Empty;

    public string Document { get; private set; } = string.Empty;

    public string Assistant { get; private set; } = string.Empty;

    public string AssistantToken { get; private set; } = string.Empty;

    public string Agent { get; private set; } = string.Empty;

    public string AgentToken { get; private set; } = string.Empty;

    /// <summary>The host's settings, which <see cref="BrowserMatrixTests"/> starts again for each browser.</summary>
    public static ApiTestHostOptions HostOptions(ScriptedCompletions script) => new()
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
            ["PrismRag:Plugins:Load:Enabled:6"] = NodesPlugin.PluginId,
            ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
            ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
        },
        Plugins =
        [
            typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly,
            typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly,
            typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly,
            typeof(NodesPlugin).Assembly,
        ],
        Configure = script.Configure,
    };

    public async ValueTask InitializeAsync()
    {
        var cancellation = TestContext.Current.CancellationToken;
        Script.Features.Add("agent");
        await _server.InitializeAsync();
        _host = await ApiTestHost.StartAsync(_server, HostOptions(Script), cancellation);
        await SeedAsync(Host.Address, cancellation);
        _playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
    }

    /// <summary>Bootstraps the administrator, and makes what the screens show, through the API.</summary>
    private async Task SeedAsync(Uri address, CancellationToken cancellation)
    {
        using (var anonymous = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = address, MaxRetries = 0 }))
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = DisplayName }, cancellationToken: cancellation);
        }

        using var session = await SessionAsync(cancellation);
        var http = session.Http;
        (await http.PostAsJsonAsync(new Uri("api/v1/provider-instances", UriKind.Relative), new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey }, cancellation)).EnsureSuccessStatusCode();
        foreach (var (capability, model) in new[] { ("embedding", ScriptedModelProvider.EmbeddingModel), ("chat", ScriptedModelProvider.ChatModel) })
        {
            (await http.PutAsJsonAsync(new Uri($"api/v1/default-models/{capability}", UriKind.Relative), new { model = $"{model}@main@{ScriptedModelProvider.ProviderId}" }, cancellation)).EnsureSuccessStatusCode();
        }

        // The dataset, with its one document parsed to the end.
        using (var created = await http.PostAsJsonAsync(new Uri("api/v1/datasets", UriKind.Relative), new { name = DatasetName }, cancellation))
        {
            created.EnsureSuccessStatusCode();
            Dataset = (await created.Content.ReadFromJsonAsync<JsonElement>(cancellation)).GetProperty("id").GetString()!;
        }

        using (var body = new MultipartFormDataContent { { new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(FileText)), "files", FileName } })
        using (var uploaded = await http.PostAsync(new Uri($"api/v1/datasets/{Dataset}/documents?autoParse=true", UriKind.Relative), body, cancellation))
        {
            uploaded.EnsureSuccessStatusCode();
            Document = (await uploaded.Content.ReadFromJsonAsync<JsonElement>(cancellation)).EnumerateArray().Single().GetProperty("id").GetString()!;
        }

        await ViewerFixture.GenerationAsync(session, Dataset, Document, 1);

        // The assistant on it, public, with an embed token for this origin.
        using (var created = await http.PostAsJsonAsync(new Uri("api/v1/assistants", UriKind.Relative), new { name = AssistantName, datasets = new[] { Dataset } }, cancellation))
        {
            created.EnsureSuccessStatusCode();
            Assistant = (await created.Content.ReadFromJsonAsync<JsonElement>(cancellation)).GetProperty("id").GetString()!;
        }

        (await http.PutAsJsonAsync(new Uri($"api/v1/assistants/{Assistant}/publishing", UriKind.Relative), new { @public = true }, cancellation)).EnsureSuccessStatusCode();
        AssistantToken = await TokenAsync(http, $"api/v1/assistants/{Assistant}/embed-tokens", address, cancellation);

        // The agent: Begin and a reply, published, public, with an embed token.
        using (var created = await http.PostAsJsonAsync(new Uri("api/v1/agents", UriKind.Relative), new { name = AgentName }, cancellation))
        {
            created.EnsureSuccessStatusCode();
            Agent = (await created.Content.ReadFromJsonAsync<JsonElement>(cancellation)).GetProperty("id").GetString()!;
        }

        using (var draft = await http.GetAsync(new Uri($"api/v1/agents/{Agent}/draft", UriKind.Relative), cancellation))
        {
            var canvas = JsonNode.Parse("""
                {"schemaVersion":"1.0","kind":"agent","nodes":[
                  {"id":"begin","type":"begin","config":{"mode":"conversational"}},
                  {"id":"reply","type":"message","config":{"text":"We open at nine, {{sys.query}}"}}],
                 "edges":[{"from":"begin","to":"reply"}]}
                """);
            using var save = new HttpRequestMessage(HttpMethod.Put, new Uri($"api/v1/agents/{Agent}/draft", UriKind.Relative)) { Content = JsonContent.Create(new { canvas }) };
            save.Headers.IfMatch.Add(draft.Headers.ETag!);
            (await http.SendAsync(save, cancellation)).EnsureSuccessStatusCode();
        }

        (await http.PostAsJsonAsync(new Uri($"api/v1/agents/{Agent}:publish", UriKind.Relative), new { notes = "First" }, cancellation)).EnsureSuccessStatusCode();
        (await http.PutAsJsonAsync(new Uri($"api/v1/agents/{Agent}/publishing", UriKind.Relative), new { @public = true, exposeInputs = false }, cancellation)).EnsureSuccessStatusCode();
        AgentToken = await TokenAsync(http, $"api/v1/agents/{Agent}/embed-tokens", address, cancellation);
    }

    private static async Task<string> TokenAsync(HttpClient http, string path, Uri address, CancellationToken cancellation)
    {
        using var issued = await http.PostAsJsonAsync(new Uri(path, UriKind.Relative), new { allowedOrigins = new[] { address.ToString().TrimEnd('/') }, expiresAt = TimeProvider.System.GetUtcNow().AddDays(1) }, cancellation);
        issued.EnsureSuccessStatusCode();
        return (await issued.Content.ReadFromJsonAsync<JsonElement>(cancellation)).GetProperty("token").GetString()!;
    }

    /// <summary>A signed-in client of the administrator.</summary>
    public async Task<PrismRagClient> SessionAsync(CancellationToken cancellation)
    {
        var session = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, MaxRetries = 0 });
        await session.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: cancellation);
        return session;
    }

    /// <summary>Sets the administrator's language and region in their profile.</summary>
    public async Task SetLocaleAsync(string locale, CancellationToken cancellation)
    {
        using var session = await SessionAsync(cancellation);
        (await session.Http.PatchAsJsonAsync(new Uri("api/v1/me", UriKind.Relative), new { locale }, cancellation)).EnsureSuccessStatusCode();
    }

    /// <summary>
    /// A browser context signed in as the administrator, in English, with the theme, language and size given for the
    /// pages it opens next.
    /// </summary>
    public Task<(IBrowserContext Context, IPage Page)> SignedInAsync(Look look) => SignedInAsync(Browser, Address, look);

    public static async Task<(IBrowserContext Context, IPage Page)> SignedInAsync(IBrowser browser, string address, Look look)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(look);
        var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = address,
            Locale = "en-GB",
            ViewportSize = new ViewportSize { Width = look.Width, Height = look.Height },
            ReducedMotion = ReducedMotion.Reduce,
        });
        var page = await context.NewPageAsync();
        await page.GotoAsync("/sign-in");
        await page.GetByLabel("Email address").FillAsync(Email);
        await page.GetByLabel("Password").FillAsync(ApiTestHost.Password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        // The home page, in whatever language the profile holds.
        await page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/", new() { Timeout = 30_000 });
        await Assertions.Expect(page.Locator("h1").First).ToBeVisibleAsync(new() { Timeout = 30_000 });
        await LookAsync(context, look);
        return (context, page);
    }

    /// <summary>A browser context, not signed in, with the theme, language and size given.</summary>
    public async Task<(IBrowserContext Context, IPage Page)> AnonymousAsync(Look look)
    {
        ArgumentNullException.ThrowIfNull(look);
        var context = await Browser.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = Address,
            Locale = "en-GB",
            ViewportSize = new ViewportSize { Width = look.Width, Height = look.Height },
            ReducedMotion = ReducedMotion.Reduce,
        });
        await LookAsync(context, look);
        return (context, await context.NewPageAsync());
    }

    // The theme and the language are what this browser keeps; they apply to every page opened from now on. So does the
    // count of the page's requests still unanswered, which TopScreens.OpenAsync waits on.
    private static async Task LookAsync(IBrowserContext context, Look look)
    {
        await context.AddInitScriptAsync($"window.localStorage.setItem('prismrag.theme', '{(look.Dark ? "dark" : "light")}');"
            + (look.Language is null ? string.Empty : $"window.localStorage.setItem('prismrag.language', '{look.Language}');"));
        await context.AddInitScriptAsync(TopScreens.CountRequests);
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

/// <summary>How a browser shows the pages: the theme, the language this browser keeps, and the size of the window.</summary>
public sealed record Look(bool Dark = false, string? Language = null, int Width = 1366, int Height = 900);

/// <summary>A screen of the top 20, by its name, its address and whether it needs a session.</summary>
public sealed record Screen(string Name, string Path, bool SignedIn = true);

/// <summary>
/// The top 20 screens (WP-9.11): those of journeys J1 and J3 and of the daily work around them. The list is the one in
/// <c>docs/accessibility.md</c>; a change here changes it there.
/// </summary>
internal static class TopScreens
{
    public static IReadOnlyList<Screen> Of(ScreensFixture fixture) =>
    [
        new("sign in", "/sign-in", SignedIn: false),
        new("forgot password", "/forgot-password", SignedIn: false),
        new("home", "/"),
        new("datasets", "/datasets"),
        new("documents", $"/datasets/{fixture.Dataset}"),
        new("chunk viewer", $"/datasets/{fixture.Dataset}/documents/{fixture.Document}/chunks"),
        new("retrieval test", $"/datasets/{fixture.Dataset}/test"),
        new("dataset settings", $"/datasets/{fixture.Dataset}/settings"),
        new("assistants", "/chat"),
        new("chat", $"/chat/{fixture.Assistant}"),
        new("assistant settings", $"/chat/{fixture.Assistant}/settings"),
        new("agents", "/agents"),
        new("agent templates", "/agents/templates"),
        new("agent canvas", $"/agents/{fixture.Agent}"),
        new("agent runs", $"/agents/{fixture.Agent}/runs"),
        new("model providers", "/settings/models"),
        new("profile", "/profile"),
        new("members", "/members"),
        new("API keys", "/api-keys"),
        new("system status", "/admin/status"),
    ];

    /// <summary>
    /// Counts the requests the page has made and not yet had an answer to, and when that count last changed. A stream
    /// counts until its answer starts, so a page that follows one is still quiet once it is open.
    /// </summary>
    public const string CountRequests = """
        (() => {
          if (window.__prismragRequests) return;
          const requests = window.__prismragRequests = { pending: 0, changed: performance.now() };
          const fetch = window.fetch;
          window.fetch = (...parts) => {
            requests.pending++;
            requests.changed = performance.now();
            const settled = () => { requests.pending--; requests.changed = performance.now(); };
            return fetch.apply(window, parts).then(response => { settled(); return response; }, error => { settled(); throw error; });
          };
        })();
        """;

    /// <summary>
    /// Opens a screen and waits until it has drawn: its first-level heading is there, nothing is still loading, every
    /// request it made has been answered and none has started for a third of a second, and no animation is running. A
    /// section that reads its data after the heading is drawn was otherwise audited, or photographed, half drawn on a
    /// loaded machine (D-R1-14, D-R1-28).
    /// </summary>
    public static async Task OpenAsync(IPage page, Screen screen)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(screen);
        await page.GotoAsync(screen.Path);
        await Assertions.Expect(page.Locator("h1").First).ToBeVisibleAsync(new() { Timeout = 30_000 });
        await Assertions.Expect(page.Locator(".fui-Spinner")).ToHaveCountAsync(0, new() { Timeout = 30_000 });
        await page.WaitForFunctionAsync(
            "() => { const requests = window.__prismragRequests; return !requests || (requests.pending === 0 && performance.now() - requests.changed > 300); }",
            null,
            new() { Timeout = 30_000 });
        await Assertions.Expect(page.Locator(".fui-Spinner")).ToHaveCountAsync(0, new() { Timeout = 30_000 });
        await page.WaitForFunctionAsync("() => document.getAnimations().every(animation => animation.playState !== 'running')");
    }
}
