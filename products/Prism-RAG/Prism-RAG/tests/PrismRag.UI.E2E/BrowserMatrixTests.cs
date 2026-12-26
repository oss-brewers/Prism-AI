using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace PrismRag.UI.E2E;

/// <summary>
/// The browser matrix (NFR-COMP, WP-9.11), run at night: journeys J1 and J3 in each browser the nightly run names in
/// <c>PRISM_RAG_BROWSER_MATRIX</c>, separated by commas: <c>chromium</c>, <c>firefox</c> and <c>webkit</c> as Playwright
/// installs them; <c>chrome</c> and <c>msedge</c>, the Chromium-based browsers installed on the machine; and
/// <c>previous-chromium</c>, <c>previous-firefox</c> and <c>previous-webkit</c>, the previous major version of an engine,
/// from the executable that <c>PRISM_RAG_BROWSER_PREVIOUS_CHROMIUM</c> (and so on) names. A browser not named is skipped.
/// </summary>
[Collection(ScreenTours.Name)]
[Trait("Schedule", "Nightly")]
public sealed class BrowserMatrixTests(ScreensFixture fixture)
{
    public const string MatrixVariable = "PRISM_RAG_BROWSER_MATRIX";

    private static Task Expect(ILocator locator) => Assertions.Expect(locator).ToBeVisibleAsync(new() { Timeout = 30_000 });

    /// <summary>The browsers the nightly run asked for.</summary>
    public static IReadOnlySet<string> Requested() =>
        (Environment.GetEnvironmentVariable(MatrixVariable) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private async Task<IBrowser> LaunchAsync(string browser)
    {
        var options = new BrowserTypeLaunchOptions { Headless = true };
        if (browser.StartsWith("previous-", StringComparison.Ordinal))
        {
            var variable = $"PRISM_RAG_BROWSER_PREVIOUS_{browser["previous-".Length..].ToUpperInvariant()}";
            options.ExecutablePath = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrEmpty(options.ExecutablePath))
            {
                Assert.Skip($"{browser} is in the matrix, but {variable} names no executable.");
            }
        }

        var engine = browser.Replace("previous-", string.Empty, StringComparison.Ordinal);
        return engine switch
        {
            "firefox" => await fixture.Playwright.Firefox.LaunchAsync(options),
            "webkit" => await fixture.Playwright.Webkit.LaunchAsync(options),
            "chrome" or "msedge" => await ChannelAsync(engine),
            _ => await fixture.Playwright.Chromium.LaunchAsync(options),
        };
    }

    // A Chromium-based browser by its channel is the machine's own: one the machine does not have is skipped.
    private async Task<IBrowser> ChannelAsync(string channel)
    {
        try
        {
            return await fixture.Playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true, Channel = channel });
        }
        catch (PlaywrightException missing)
        {
            Assert.Skip($"{channel} is in the matrix, but this machine does not have it: {missing.Message.Split('\n')[0]}");
            throw;
        }
    }

    [Theory]
    [InlineData("chromium")]
    [InlineData("firefox")]
    [InlineData("webkit")]
    [InlineData("chrome")]
    [InlineData("msedge")]
    [InlineData("previous-chromium")]
    [InlineData("previous-firefox")]
    [InlineData("previous-webkit")]
    public async Task Journeys_J1_and_J3__run_in(string browser)
    {
        if (!Requested().Contains(browser))
        {
            Assert.Skip($"{browser} is not in {MatrixVariable}; the nightly run sets it.");
        }

        await using var launched = await LaunchAsync(browser);
        var (context, page) = await ScreensFixture.SignedInAsync(launched, fixture.Address, new Look());
        await using var _ = context;

        // J1, steps 5 to 7, on the dataset and assistant the host was given.
        await page.GotoAsync($"/datasets/{fixture.Dataset}");
        await Expect(page.GetByRole(AriaRole.Table, new() { Name = "Documents" }).GetByText("Succeeded", new() { Exact = true }));
        await page.GetByRole(AriaRole.Link, new() { Name = ScreensFixture.FileName }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Chunks", Exact = true }).GetByText(ScreensFixture.FileText));
        await page.GotoAsync($"/datasets/{fixture.Dataset}/test");
        await page.GetByRole(AriaRole.Textbox, new() { Name = "Question" }).FillAsync("annual leave");
        await page.GetByRole(AriaRole.Button, new() { Name = "Search" }).ClickAsync();
        await Expect(page.GetByLabel("Result 1"));
        await page.GotoAsync($"/chat/{fixture.Assistant}");
        fixture.Script.AnswerStreaming("Annual leave is ", "twenty-five days [ID:", "1].");
        var question = page.GetByRole(AriaRole.Textbox, new() { Name = "Your question" });
        await question.FillAsync("How much annual leave do I get?");
        await question.PressAsync("Enter");
        var messages = page.GetByRole(AriaRole.Region, new() { Name = "Messages" });
        await Expect(messages.Locator("p", new() { HasTextString = "Annual leave is twenty-five days." }).Last);
        await Expect(messages.GetByRole(AriaRole.Button, new() { Name = $"Source 1: {ScreensFixture.FileName}" }).Last);

        // J3, steps 1, 4 and 5: an agent from a template, a test run, version 1.
        await page.GotoAsync("/agents/templates");
        var template = page.GetByRole(AriaRole.Group, new() { Name = "Knowledge Q&A" });
        await template.GetByRole(AriaRole.Textbox, new() { Name = "Name of the agent" }).FillAsync($"Agent in {browser}");
        await template.GetByRole(AriaRole.Button, new() { Name = "Use this template" }).ClickAsync();
        await Expect(Canvas.Node(page, "begin"));
        fixture.Script.AnswerStreaming("Glad ", "to help.");
        await page.GetByRole(AriaRole.Tab, new() { Name = "Run" }).ClickAsync();
        var run = page.GetByRole(AriaRole.Region, new() { Name = "Test run" });
        await run.GetByRole(AriaRole.Textbox, new() { Name = "Message" }).FillAsync("Help?");
        await run.GetByRole(AriaRole.Button, new() { Name = "Run" }).ClickAsync();
        await Expect(run.GetByText("Succeeded", new() { Exact = true }));
        await page.GetByRole(AriaRole.Tab, new() { Name = "Versions" }).ClickAsync();
        await page.GetByRole(AriaRole.Textbox, new() { Name = "What changed" }).FillAsync("First version");
        await page.GetByRole(AriaRole.Button, new() { Name = "Publish" }).ClickAsync();
        await Expect(page.GetByText(new Regex("^Version 1$")));
    }
}
