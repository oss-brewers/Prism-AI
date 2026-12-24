using Microsoft.Playwright;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Models;

namespace PrismRag.UI.E2E;

/// <summary>
/// Step 3 of journey J1 in a browser: the first administrator adds a model provider instance, checks its connection,
/// picks the default chat and embedding models, and tries the chat model in the playground. The scripted provider
/// stands in for a real one, in its echo mode.
/// </summary>
public sealed class ModelSetupJourneyTests(ShellFixture fixture) : IClassFixture<ShellFixture>
{
    private const string Email = "models-admin@example.com";

    // What the browser logged and the requests it saw fail, for the message of a step that fails.
    private static readonly List<string> _console = [];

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
            throw new InvalidOperationException($"{failure.Message}{Environment.NewLine}The page at {page.Url} showed:{Environment.NewLine}{await page.InnerTextAsync("body")}{Environment.NewLine}The browser said:{Environment.NewLine}{string.Join(Environment.NewLine, _console)}", failure);
        }
    }

    [Fact]
    public async Task Add_a_provider_check_it_choose_the_defaults_and_try_a_model()
    {
        var address = fixture.Host.Address.ToString().TrimEnd('/');
        await using var context = await fixture.Browser.NewContextAsync(new BrowserNewContextOptions { BaseURL = address, Locale = "en-GB" });
        var page = await context.NewPageAsync();
        page.Console += (_, message) => _console.Add($"{message.Type}: {message.Text}");
        page.RequestFailed += (_, request) => _console.Add($"failed: {request.Method} {request.Url}");
        page.Response += (_, response) =>
        {
            if (response.Status >= 400)
            {
                _console.Add($"answered {response.Status}: {response.Request.Method} {response.Url}");
            }
        };

        await page.GotoAsync("/bootstrap");
        await page.GetByLabel("Bootstrap code").FillAsync(ApiTestHost.BootstrapCode);
        await page.GetByLabel("Name").FillAsync("Administrator");
        await page.GetByLabel("Email address").FillAsync(Email);
        await page.GetByLabel("Password").FillAsync(ApiTestHost.Password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Create administrator" }).ClickAsync();
        await page.WaitForURLAsync("**/sign-in");
        await page.GetByLabel("Email address").FillAsync(Email);
        await page.GetByLabel("Password").FillAsync(ApiTestHost.Password);
        await page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Welcome, Administrator" }));

        // Add the provider: its schema's settings are in the form, and the key is written, never shown.
        await page.GetByRole(AriaRole.Link, new() { Name = "Model providers" }).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Model providers", Level = 1 }));
        await Accessibility.AssertAccessibleAsync(page, "model providers");
        await page.GetByRole(AriaRole.Button, new() { Name = "Add Scripted models (testing)" }).ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog);
        await Expect(dialog);
        await Accessibility.AssertAccessibleAsync(page, "add provider");
        await dialog.GetByRole(AriaRole.Textbox, new() { Name = "Name" }).FillAsync("main");
        await dialog.GetByLabel("API key").FillAsync(ScriptedModelProvider.ValidKey);
        await dialog.GetByRole(AriaRole.Combobox, new() { Name = "Mode" }).ClickAsync();
        await page.GetByRole(AriaRole.Option, new() { Name = "echo" }).ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Add provider" }).ClickAsync();
        await ShowingThePageAsync(page, () => Assertions.Expect(dialog).ToBeHiddenAsync());

        // Check the connection, and see the models it lists.
        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "main" }));
        await page.GetByRole(AriaRole.Button, new() { Name = "Check connection" }).ClickAsync();
        await Expect(page.GetByText("Connected in"));
        await Expect(page.GetByRole(AriaRole.Cell, new() { Name = ScriptedModelProvider.ChatModel, Exact = true }));
        await Accessibility.AssertAccessibleAsync(page, "model providers with an instance");

        // Pick the defaults.
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Chat" }).ClickAsync();
        await page.GetByRole(AriaRole.Option, new() { Name = ScriptedModelProvider.ChatModel }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Combobox, new() { Name = "Chat" })).ToHaveTextAsync($"{ScriptedModelProvider.ChatModel} (default)");
        await page.GetByRole(AriaRole.Combobox, new() { Name = "Embedding" }).ClickAsync();
        await page.GetByRole(AriaRole.Option, new() { Name = ScriptedModelProvider.EmbeddingModel }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Combobox, new() { Name = "Embedding" })).ToHaveTextAsync($"{ScriptedModelProvider.EmbeddingModel} (default)");

        // Try the chat model: its answer streams into the dialog.
        await page.GetByRole(AriaRole.Row, new() { Name = ScriptedModelProvider.ChatModel }).GetByRole(AriaRole.Button, new() { Name = "Try" }).ClickAsync();
        var playground = page.GetByRole(AriaRole.Dialog, new() { Name = $"Try {ScriptedModelProvider.ChatModel}" });
        await Expect(playground);
        await playground.GetByRole(AriaRole.Textbox, new() { Name = "Prompt" }).FillAsync("Hello there");
        await playground.GetByRole(AriaRole.Button, new() { Name = "Send" }).ClickAsync();
        await Expect(playground.GetByText("You said: Hello there"));
        await Expect(playground.GetByText("tokens in"));
        await Accessibility.AssertAccessibleAsync(page, "playground");
    }
}
