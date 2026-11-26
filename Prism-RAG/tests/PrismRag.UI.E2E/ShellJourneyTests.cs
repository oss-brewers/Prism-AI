using System.Text.Json;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.UI.E2E;

/// <summary>The API host on a port, serving the web client that ./build.ps1 web-build wrote, and a browser to drive it.</summary>
public sealed class ShellFixture : IAsyncLifetime
{
    private readonly PostgresFixture _server = new();
    private ApiTestHost? _host;
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public IBrowser Browser => _browser ?? throw new InvalidOperationException("The browser was not started.");

    /// <summary>The built web client: <c>src/Web/prismrag-web/dist</c> of the solution these tests were built in.</summary>
    public static string WebRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
        {
            folder = folder.Parent;
        }

        var dist = Path.Combine(folder?.FullName ?? throw new InvalidOperationException("The solution folder was not found above the test assembly."), "src", "Web", "prismrag-web", "dist");
        return File.Exists(Path.Combine(dist, "index.html"))
            ? dist
            : throw new InvalidOperationException($"There is no built web client in {dist}. Build it first: ./build.ps1 web-build (test-ui does).");
    }

    public async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        _host = await ApiTestHost.StartAsync(_server, new ApiTestHostOptions { OnPort = true, WebRoot = WebRoot() }, TestContext.Current.CancellationToken);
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

public sealed class ShellJourneyTests(ShellFixture fixture) : IClassFixture<ShellFixture>
{
    private const string Email = "operator@example.com";
    private const string Name = "Operator";

    /// <summary>The rules the audit applies: WCAG 2.2 levels A and AA, and the earlier versions they include (NFR-UX-001).</summary>
    private static readonly AxeRunOptions _audit = new() { RunOnly = new RunOnlyOptions { Type = "tag", Values = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"] } };

    /// <summary>
    /// The audit leaves out the focus guards of the design system's focus manager (Tabster): hidden elements it puts
    /// around a focus group only to pass focus on, never to hold it, which the hidden-focus rule cannot tell apart.
    /// </summary>
    private static readonly AxeRunContext _audited = new() { Exclude = [new AxeSelector("[data-tabster-dummy]")] };

    private static async Task AssertAccessibleAsync(IPage page, string where)
    {
        var result = await page.RunAxe(_audited, _audit);
        result.Violations.Select(violation => $"{violation.Id}: {violation.Help} ({string.Join(", ", violation.Nodes.Select(node => node.Target?.ToString()))})")
            .Should().BeEmpty("the {0} page meets WCAG 2.2 AA", where);
    }

    [Fact]
    public async Task Bootstrap_sign_in_create_a_key_invite_a_member_and_switch_workspace()
    {
        var address = fixture.Host.Address.ToString().TrimEnd('/');
        await using var context = await fixture.Browser.NewContextAsync(new BrowserNewContextOptions { BaseURL = address, Locale = "en-GB" });
        var page = await context.NewPageAsync();
        var refused = new List<string>();
        page.Console += (_, message) =>
        {
            if (message.Text.Contains("Content Security Policy", StringComparison.OrdinalIgnoreCase))
            {
                refused.Add(message.Text);
            }
        };

        // Bootstrap: the first administrator, with the code the host was given.
        await page.GotoAsync("/bootstrap");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Set up Prism-RAG" }));
        await AssertAccessibleAsync(page, "bootstrap");
        await page.GetByLabel("Bootstrap code").FillAsync(ApiTestHost.BootstrapCode);
        await page.GetByLabel("Name").FillAsync(Name);
        await page.GetByLabel("Email address").FillAsync(Email);
        await page.GetByLabel("Password").FillAsync(ApiTestHost.Password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Create administrator" }).ClickAsync();

        // Sign in, and land on the home page.
        await page.WaitForURLAsync("**/sign-in");
        await AssertAccessibleAsync(page, "sign-in");
        await page.GetByLabel("Email address").FillAsync(Email);
        await page.GetByLabel("Password").FillAsync(ApiTestHost.Password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = $"Welcome, {Name}" }));
        await AssertAccessibleAsync(page, "home");

        // Create a key: its secret is shown once.
        await page.GetByRole(AriaRole.Link, new() { Name = "API keys" }).ClickAsync();
        await Expect(page.GetByText("You have no API keys in this workspace."));
        await AssertAccessibleAsync(page, "API keys");
        await page.GetByRole(AriaRole.Textbox, new() { Name = "Name" }).FillAsync("journey");
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "chat:use" }).CheckAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Create key" }).ClickAsync();
        var secret = page.GetByLabel("Your new key (shown once)");
        await Assertions.Expect(secret).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("^prismrag_"));
        await Expect(page.GetByRole(AriaRole.Cell, new() { Name = "journey" }));
        await AssertAccessibleAsync(page, "API keys with a new key");

        // Revoke it after confirming: the dialog takes focus, so a screen reader reaches it and its buttons.
        await page.GetByRole(AriaRole.Button, new() { Name = "I have copied it" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Revoke" }).ClickAsync();
        var confirm = page.GetByRole(AriaRole.Dialog, new() { Name = "Revoke key" });
        await Expect(confirm);
        await AssertAccessibleAsync(page, "API keys with the revoke dialog");
        await confirm.GetByRole(AriaRole.Button, new() { Name = "Revoke" }).ClickAsync();
        await Assertions.Expect(confirm).ToBeHiddenAsync();
        await Expect(page.GetByRole(AriaRole.Cell, new() { Name = "Revoked" }));

        // A team workspace, made through the API with the browser's own session.
        var antiforgery = await context.APIRequest.GetAsync("/api/v1/auth/antiforgery");
        var token = JsonDocument.Parse(await antiforgery.TextAsync()).RootElement.GetProperty("token").GetString()!;
        var team = await context.APIRequest.PostAsync("/api/v1/workspaces", new APIRequestContextOptions { DataObject = new { name = "Team" }, Headers = new Dictionary<string, string> { ["X-CSRF-TOKEN"] = token } });
        team.Status.Should().Be(201, await team.TextAsync());

        // Switch to it, and invite a member there.
        await page.ReloadAsync();
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Workspace" }).ClickAsync();
        await page.GetByRole(AriaRole.Option, new() { Name = "Team" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Members" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Members of Team" }));
        await Expect(page.GetByRole(AriaRole.Cell, new() { Name = Email }));
        await AssertAccessibleAsync(page, "members");
        await page.GetByRole(AriaRole.Textbox, new() { Name = "Email address" }).FillAsync("colleague@example.com");
        await page.GetByRole(AriaRole.Button, new() { Name = "Send invitation" }).ClickAsync();
        await ShowingThePageAsync(page, () => Assertions.Expect(page.GetByLabel("Invitation link")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("accept-invitation\\?token=")));
        await Expect(page.GetByRole(AriaRole.Cell, new() { Name = "colleague@example.com" }));
        await AssertAccessibleAsync(page, "members with an invitation");

        // The key was made in the personal workspace, so the team's list has none.
        await page.GetByRole(AriaRole.Link, new() { Name = "API keys" }).ClickAsync();
        await Expect(page.GetByText("You have no API keys in this workspace."));

        refused.Should().BeEmpty("the content security policy admits every style the client writes, by its nonce");
    }

    [Fact]
    public async Task An_address_without_a_session__goes_to_sign_in_and_back()
    {
        var address = fixture.Host.Address.ToString().TrimEnd('/');
        await using var context = await fixture.Browser.NewContextAsync(new BrowserNewContextOptions { BaseURL = address });
        var page = await context.NewPageAsync();

        var response = await page.GotoAsync("/members");

        response!.Headers.Should().ContainKey("content-security-policy");
        await page.WaitForURLAsync("**/sign-in?returnTo=%2Fmembers");
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Sign in" }));
    }

    private static Task Expect(ILocator locator) => Assertions.Expect(locator).ToBeVisibleAsync();

    /// <summary>Runs a step, and when it fails says what the page showed, which a locator's failure alone does not.</summary>
    private static async Task ShowingThePageAsync(IPage page, Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (PlaywrightException failure)
        {
            throw new InvalidOperationException($"{failure.Message}{Environment.NewLine}The page at {page.Url} showed:{Environment.NewLine}{await page.InnerTextAsync("body")}", failure);
        }
    }
}
