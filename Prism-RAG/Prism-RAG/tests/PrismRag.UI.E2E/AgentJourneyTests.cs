using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Plugins.Nodes;
using PrismRag.Plugins.Tools.Http;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace PrismRag.UI.E2E;

/// <summary>
/// The API host on a port serving the built web client, with the agent canvas's node types and the HTTP request node,
/// the chat model's answers scripted, and a fake order API on this machine that the HTTP request node may reach.
/// </summary>
public sealed class AgentJourneyFixture : IAsyncLifetime
{
    public const string Email = "agents-admin@example.com";

    private readonly PostgresFixture _server = new();
    private ApiTestHost? _host;
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private PrismRagClient? _session;

    public ScriptedCompletions Script { get; } = new() { ScriptRetrieval = false };

    /// <summary>The order API: <c>/orders/A-17</c> answers; <c>/orders/unknown</c> is not found, which fails the node at once.</summary>
    public WireMockServer Orders { get; } = WireMockServer.Start();

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public IBrowser Browser => _browser ?? throw new InvalidOperationException("The browser was not started.");

    public PrismRagClient Session => _session ?? throw new InvalidOperationException("The host was not started.");

    /// <summary>The order API's address, by the loopback address the host is allowed to reach.</summary>
    public Uri OrdersUrl => new($"http://127.0.0.1:{Orders.Ports[0]}");

    public async ValueTask InitializeAsync()
    {
        var cancellation = TestContext.Current.CancellationToken;
        Orders.Given(Request.Create().WithPath("/orders/A-17").UsingGet()).RespondWith(Response.Create().WithHeader("Content-Type", "application/json").WithBody("""{"order":"A-17","status":"shipped"}"""));
        Orders.Given(Request.Create().WithPath("/orders/unknown").UsingGet()).RespondWith(Response.Create().WithStatusCode(404).WithBody("no such order"));

        // The server's first answer takes seconds while it warms up; it gives it now, not in the middle of a test run.
        await using (var clients = new ServiceCollection().AddHttpClient().BuildServiceProvider())
        {
            using var warmUp = clients.GetRequiredService<IHttpClientFactory>().CreateClient();
            warmUp.Timeout = TimeSpan.FromSeconds(60);
            using var answer = await warmUp.GetAsync(new Uri(OrdersUrl, "/orders/A-17"), cancellation);
            answer.EnsureSuccessStatusCode();
        }

        Script.Features.Add("agent");
        await _server.InitializeAsync();
        var settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
        {
            ["PrismRag:Plugins:Load:Enabled:6"] = NodesPlugin.PluginId,
            ["PrismRag:Plugins:Load:Enabled:7"] = HttpToolsPlugin.PluginId,
            ["PrismRag:Http:Outbound:AllowedHosts:0"] = "127.0.0.1",
        };
        _host = await ApiTestHost.StartAsync(
            _server,
            new ApiTestHostOptions
            {
                OnPort = true,
                WebRoot = ShellFixture.WebRoot(),
                Settings = settings,
                Plugins = [.. ScriptedCompletions.Plugins, typeof(NodesPlugin).Assembly, typeof(HttpToolsPlugin).Assembly],
                Configure = Script.Configure,
            },
            cancellation);
        using (var anonymous = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, MaxRetries = 0 }))
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Administrator" }, cancellationToken: cancellation);
        }

        _session = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, MaxRetries = 0 });
        await _session.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: cancellation);
        (await _session.Http.PostAsJsonAsync(new Uri("api/v1/provider-instances", UriKind.Relative), new { providerId = PrismRag.Testing.Models.ScriptedModelProvider.ProviderId, name = "main", apiKey = PrismRag.Testing.Models.ScriptedModelProvider.ValidKey }, cancellation)).EnsureSuccessStatusCode();
        (await _session.Http.PutAsJsonAsync(new Uri("api/v1/default-models/chat", UriKind.Relative), new { model = $"{PrismRag.Testing.Models.ScriptedModelProvider.ChatModel}@main@{PrismRag.Testing.Models.ScriptedModelProvider.ProviderId}" }, cancellation)).EnsureSuccessStatusCode();
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
    }

    /// <summary>A browser signed in as the administrator.</summary>
    public async Task<(IBrowserContext Context, IPage Page)> SignInAsync()
    {
        var context = await Browser.NewContextAsync(new BrowserNewContextOptions { BaseURL = Host.Address.ToString().TrimEnd('/'), Locale = "en-GB", ViewportSize = new ViewportSize { Width = 1600, Height = 1000 } });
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
        _session?.Dispose();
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
        Orders.Stop();
        Orders.Dispose();
    }
}

/// <summary>
/// Journey J3 in a browser (product 04): an agent made from a template, its greeting and reply edited, an HTTP request
/// node to the order API added; a test run whose order branch fails, the trace that shows it, the node debugged alone and
/// fixed; version 1 published and embedded; and a later edit of the draft that leaves version 1 in production.
/// </summary>
public sealed class JourneyJ3Tests(AgentJourneyFixture fixture) : IClassFixture<AgentJourneyFixture>
{
    private static Task Expect(ILocator locator) => Assertions.Expect(locator).ToBeVisibleAsync(new() { Timeout = 15_000 });

    private static async Task ConfigureTextAsync(IPage page, string node, string field, string value)
    {
        await Canvas.Node(page, node).DblClickAsync();
        var input = page.GetByRole(AriaRole.Combobox, new() { Name = field });
        await input.FillAsync(value);
        await page.Keyboard.PressAsync("Tab");
    }

    [Fact]
    public async Task A_support_agent__is_built_from_a_template__tested__debugged__published__embedded__and_edited_while_version_1_runs()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var (context, page) = await fixture.SignInAsync();
        await using var _ = context;

        // 1. The template.
        await page.GetByRole(AriaRole.Link, new() { Name = "Agents" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Start from a template" }).ClickAsync();
        var template = page.GetByRole(AriaRole.Group, new() { Name = "Knowledge Q&A" });
        await template.GetByRole(AriaRole.Textbox, new() { Name = "Name of the agent" }).FillAsync("Support agent");
        await template.GetByRole(AriaRole.Button, new() { Name = "Use this template" }).ClickAsync();
        await Expect(Canvas.Node(page, "begin"));
        var agent = page.Url.Split('/')[^1];

        // 2. The greeting and the reply.
        await ConfigureTextAsync(page, "begin", "Greeting", "Hi! How can I help?");
        await ConfigureTextAsync(page, "message", "Text", "{{agent.content}}");

        // 3. The order API, after the Agent node.
        await Canvas.Node(page, "agent").ClickAsync();
        await page.GetByRole(AriaRole.Region, new() { Name = "Add a node" }).GetByRole(AriaRole.Button, new() { Name = "HTTP request", Exact = true }).ClickAsync();
        await Expect(Canvas.Node(page, "http_request"));
        await ConfigureTextAsync(page, "http_request", "Address", new Uri(fixture.OrdersUrl, "/orders/unknown").ToString());
        await Canvas.SavedAsync(page);

        // 4. A test run: the order branch fails, and the trace says so.
        fixture.Script.AnswerStreaming("Your order ", "is on its way.");
        await page.GetByRole(AriaRole.Tab, new() { Name = "Run" }).ClickAsync();
        var run = page.GetByRole(AriaRole.Region, new() { Name = "Test run" });
        await Expect(run.GetByText("Hi! How can I help?"));
        await run.GetByRole(AriaRole.Textbox, new() { Name = "Message" }).FillAsync("Where is my order A-17?");
        await run.GetByRole(AriaRole.Button, new() { Name = "Run" }).ClickAsync();
        await Expect(run.GetByText("Failed", new() { Exact = true }));
        await Expect(Canvas.Node(page, "http_request").Locator("[data-run-status=\"failed\"]"));
        await page.GetByRole(AriaRole.Tab, new() { Name = "Trace" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Listitem, new() { Name = "http_request, Failed" }));
        await Expect(page.GetByRole(AriaRole.Listitem, new() { Name = "agent, Done" }));

        // The failing node alone, with sample input.
        await Canvas.Node(page, "http_request").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Debug http_request alone" }).ClickAsync();
        var debug = page.GetByRole(AriaRole.Dialog);
        await debug.GetByRole(AriaRole.Textbox, new() { Name = "The user's message (sys.query)" }).FillAsync("A-17");
        await debug.GetByRole(AriaRole.Button, new() { Name = "Run the node" }).ClickAsync();
        await Expect(debug.GetByText("The run ended: failed"));
        await debug.GetByRole(AriaRole.Button, new() { Name = "Close" }).ClickAsync();

        // Fixed, and run again.
        await ConfigureTextAsync(page, "http_request", "Address", new Uri(fixture.OrdersUrl, "/orders/A-17").ToString());
        await Canvas.SavedAsync(page);
        fixture.Script.AnswerStreaming("Your order ", "has shipped.");
        await page.GetByRole(AriaRole.Tab, new() { Name = "Run" }).ClickAsync();
        await run.GetByRole(AriaRole.Textbox, new() { Name = "Message" }).FillAsync("And now?");
        await run.GetByRole(AriaRole.Button, new() { Name = "Run" }).ClickAsync();
        await Expect(run.GetByText("Succeeded", new() { Exact = true }));
        await Expect(run.GetByText("Your order has shipped."));

        // 5. Version 1, published and embedded.
        await Canvas.PublishAsync(page, "First version");
        await page.GetByRole(AriaRole.Button, new() { Name = "Embed" }).ClickAsync();
        var embed = page.GetByRole(AriaRole.Dialog);
        // The switch shows what the server keeps: it turns once the server has answered.
        await embed.GetByRole(AriaRole.Switch, new() { Name = "Open to the public" }).ClickAsync();
        await Assertions.Expect(embed.GetByRole(AriaRole.Switch, new() { Name = "Open to the public" })).ToBeCheckedAsync();
        await embed.GetByRole(AriaRole.Textbox, new() { Name = "Pages that embed it" }).FillAsync("https://help.example.com");
        await embed.GetByRole(AriaRole.Button, new() { Name = "Issue token" }).ClickAsync();
        await Assertions.Expect(embed.GetByTestId("embed-snippet")).ToContainTextAsync($"data-agent=\"{agent}\"");
        await embed.GetByRole(AriaRole.Button, new() { Name = "Close" }).ClickAsync();

        // 6. The draft edited later: production keeps version 1.
        await ConfigureTextAsync(page, "begin", "Greeting", "Hello again!");
        await Canvas.SavedAsync(page);
        using var read = await fixture.Session.Http.GetAsync(new Uri($"api/v1/agents/{agent}", UriKind.Relative), cancellation);
        var described = await read.Content.ReadFromJsonAsync<JsonElement>(cancellation);
        described.GetProperty("publishedVersion").GetInt32().Should().Be(1);
        using var versions = await fixture.Session.Http.GetAsync(new Uri($"api/v1/agents/{agent}/versions", UriKind.Relative), cancellation);
        var first = (await versions.Content.ReadFromJsonAsync<JsonElement>(cancellation)).EnumerateArray().Single();
        first.GetProperty("definitionHash").GetString().Should().NotBe(described.GetProperty("draftHash").GetString(), "the draft changed after version 1 was published");
        await Accessibility.AssertAccessibleAsync(page, "agent canvas with its run and trace");
    }
}

/// <summary>The public page of an agent in a browser (FR-AGT-053): opened by an embed token, it answers, and it is accessible.</summary>
public sealed class PublicPagesTests(AgentJourneyFixture fixture) : IClassFixture<AgentJourneyFixture>
{
    [Fact]
    public async Task A_published_public_agent__opens_with_its_embed_token__answers_a_visitor__and_passes_the_audit()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var http = fixture.Session.Http;
        using var created = await http.PostAsJsonAsync(new Uri("api/v1/agents", UriKind.Relative), new { name = "Opening hours" }, cancellation);
        created.EnsureSuccessStatusCode();
        var agent = (await created.Content.ReadFromJsonAsync<JsonElement>(cancellation)).GetProperty("id").GetString()!;
        using (var draft = await http.GetAsync(new Uri($"api/v1/agents/{agent}/draft", UriKind.Relative), cancellation))
        {
            var canvas = JsonNode.Parse("""
                {"schemaVersion":"1.0","kind":"agent","nodes":[
                  {"id":"begin","type":"begin","config":{"mode":"conversational"}},
                  {"id":"reply","type":"message","config":{"text":"We open at nine, {{sys.query}}"}}],
                 "edges":[{"from":"begin","to":"reply"}]}
                """);
            using var save = new HttpRequestMessage(HttpMethod.Put, new Uri($"api/v1/agents/{agent}/draft", UriKind.Relative)) { Content = JsonContent.Create(new { canvas }) };
            save.Headers.IfMatch.Add(draft.Headers.ETag!);
            (await http.SendAsync(save, cancellation)).EnsureSuccessStatusCode();
        }

        (await http.PostAsJsonAsync(new Uri($"api/v1/agents/{agent}:publish", UriKind.Relative), new { notes = "First" }, cancellation)).EnsureSuccessStatusCode();
        (await http.PutAsJsonAsync(new Uri($"api/v1/agents/{agent}/publishing", UriKind.Relative), new { @public = true, exposeInputs = false }, cancellation)).EnsureSuccessStatusCode();
        var address = fixture.Host.Address.ToString().TrimEnd('/');
        using var issued = await http.PostAsJsonAsync(new Uri($"api/v1/agents/{agent}/embed-tokens", UriKind.Relative), new { allowedOrigins = new[] { address }, expiresAt = TimeProvider.System.GetUtcNow().AddDays(1) }, cancellation);
        issued.EnsureSuccessStatusCode();
        var token = (await issued.Content.ReadFromJsonAsync<JsonElement>(cancellation)).GetProperty("token").GetString()!;

        await using var context = await fixture.Browser.NewContextAsync(new BrowserNewContextOptions { BaseURL = address, Locale = "en-GB" });
        var page = await context.NewPageAsync();
        await page.GotoAsync($"/public/agents/{agent}?token={Uri.EscapeDataString(token)}");
        await Assertions.Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Opening hours" })).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Accessibility.AssertAccessibleAsync(page, "public agent");
        await page.GetByRole(AriaRole.Textbox, new() { Name = "Your message" }).FillAsync("visitor");
        await page.GetByRole(AriaRole.Button, new() { Name = "Send" }).ClickAsync();
        await Assertions.Expect(page.GetByText("We open at nine, visitor")).ToBeVisibleAsync(new() { Timeout = 15_000 });

        await page.GotoAsync($"/public/agents/{agent}?token=not-a-token");
        await Assertions.Expect(page.GetByRole(AriaRole.Alert)).ToHaveTextAsync("This agent is not available.");
    }
}
