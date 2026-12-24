using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.UI.E2E;

/// <summary>The API host on a port serving the built web client, with the chat model's answers scripted.</summary>
public sealed class WidgetFixture : IAsyncLifetime
{
    private readonly PostgresFixture _server = new();
    private ApiTestHost? _host;
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public ScriptedCompletions Script { get; } = new() { ScriptRetrieval = false };

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public IBrowser Browser => _browser ?? throw new InvalidOperationException("The browser was not started.");

    public async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        _host = await ApiTestHost.StartAsync(
            _server,
            new ApiTestHostOptions { OnPort = true, WebRoot = ShellFixture.WebRoot(), Settings = ScriptedCompletions.Settings, Plugins = ScriptedCompletions.Plugins, Configure = Script.Configure },
            TestContext.Current.CancellationToken);
        _playwright = await Playwright.CreateAsync();
        // The sites that embed the widget are public names the test serves, and the host listens on this machine: the
        // browser's checks of local network access would refuse a public page what it loads from here. A platform is
        // served from a public address, where the checks do not apply.
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            Args = ["--disable-features=LocalNetworkAccessChecks,BlockInsecurePrivateNetworkRequests,PrivateNetworkAccessSendPreflights"],
        });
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
/// The widget of a public assistant in a browser (FR-CHAT-019): a page on an origin the embed token allows mounts it and
/// asks a question through it; a page on another origin gets a frame the browser refuses to show.
/// </summary>
public sealed class WidgetScriptTests(WidgetFixture fixture) : IClassFixture<WidgetFixture>
{
    private const string Email = "widget-admin@example.com";

    private const string Shop = "http://shop.example.com";

    private const string Elsewhere = "http://elsewhere.example.com";

    [Fact]
    public async Task The_widget__mounts_on_an_allowed_origin__and_is_blocked_on_another()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var (assistant, token) = await PublishAsync(cancellation);
        var host = fixture.Host.Address.ToString().TrimEnd('/');
        await using var context = await fixture.Browser.NewContextAsync(new BrowserNewContextOptions { Locale = "en-GB" });

        // The two sites that embed it, served by the test: the same page on each.
        var embedding = $"""<!doctype html><html lang="en"><head><title>Shop</title></head><body><h1>Our shop</h1><script src="{host}/embed/v1.js" data-assistant="{assistant}" data-token="{token}" data-title="Shop helper chat"></script></body></html>""";
        foreach (var site in new[] { Shop, Elsewhere })
        {
            await context.RouteAsync($"{site}/**", route => route.FulfillAsync(new RouteFulfillOptions { ContentType = "text/html", Body = embedding }));
        }

        var allowed = await context.NewPageAsync();
        await allowed.GotoAsync($"{Shop}/");
        var widget = allowed.FrameLocator("iframe[data-prismrag-widget]");
        await Assertions.Expect(widget.GetByRole(AriaRole.Heading, new() { Name = "Chat with Shop helper" })).ToBeVisibleAsync(new() { Timeout = 30_000 });
        fixture.Script.AnswerStreaming("We open ", "at nine.");
        await widget.GetByRole(AriaRole.Textbox, new() { Name = "Your question" }).FillAsync("When do you open?");
        await widget.GetByRole(AriaRole.Button, new() { Name = "Send" }).ClickAsync();
        await Assertions.Expect(widget.GetByText("We open at nine.")).ToBeVisibleAsync(new() { Timeout = 30_000 });

        var blocked = await context.NewPageAsync();
        var refused = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        blocked.Console += (_, message) =>
        {
            if (message.Text.Contains("frame-ancestors", StringComparison.Ordinal))
            {
                refused.TrySetResult(message.Text);
            }
        };
        await blocked.GotoAsync($"{Elsewhere}/");
        await Assertions.Expect(blocked.Locator("iframe[data-prismrag-widget]")).ToHaveCountAsync(1);
        // The browser's message names the origins the policy allows: the shop's, not this page's.
        (await refused.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellation)).Should().Contain($"frame-ancestors 'self' {Shop}");
        await Assertions.Expect(blocked.FrameLocator("iframe[data-prismrag-widget]").GetByRole(AriaRole.Heading, new() { Name = "Chat with Shop helper" })).ToHaveCountAsync(0);
    }

    // A public assistant of the administrator's, and an embed token for it that allows the shop's origin.
    private async Task<(string Assistant, string Token)> PublishAsync(CancellationToken cancellation)
    {
        using (var anonymous = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = fixture.Host.Address, MaxRetries = 0 }))
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Administrator" }, cancellationToken: cancellation);
        }

        using var session = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = fixture.Host.Address, MaxRetries = 0 });
        await session.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: cancellation);
        session.Workspace = (await session.V1.Workspaces.PostAsync(new CreateWorkspaceRequest { Name = "Shop" }, cancellationToken: cancellation))!.Id;
        (await session.Http.PostAsJsonAsync(new Uri("api/v1/provider-instances", UriKind.Relative), new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey }, cancellation)).EnsureSuccessStatusCode();
        (await session.Http.PutAsJsonAsync(new Uri("api/v1/default-models/chat", UriKind.Relative), new { model = $"{ScriptedModelProvider.ChatModel}@main@{ScriptedModelProvider.ProviderId}" }, cancellation)).EnsureSuccessStatusCode();
        using var created = await session.Http.PostAsJsonAsync(new Uri("api/v1/assistants", UriKind.Relative), new { name = "Shop helper" }, cancellation);
        created.EnsureSuccessStatusCode();
        var assistant = (await created.Content.ReadFromJsonAsync<JsonElement>(cancellation)).GetProperty("id").GetString()!;
        (await session.Http.PutAsJsonAsync(new Uri($"api/v1/assistants/{assistant}/publishing", UriKind.Relative), new { @public = true }, cancellation)).EnsureSuccessStatusCode();
        using var issued = await session.Http.PostAsJsonAsync(new Uri($"api/v1/assistants/{assistant}/embed-tokens", UriKind.Relative), new { allowedOrigins = new[] { Shop }, expiresAt = TimeProvider.System.GetUtcNow().AddDays(1) }, cancellation);
        issued.EnsureSuccessStatusCode();
        return (assistant, (await issued.Content.ReadFromJsonAsync<JsonElement>(cancellation)).GetProperty("token").GetString()!);
    }
}
