using System.Text.RegularExpressions;
using Microsoft.Playwright;
using PrismRag.Testing.ApiHost;

namespace PrismRag.UI.E2E;

/// <summary>How the tours of the screens fail: with every finding, not the first.</summary>
internal static class Tours
{
    public static void Report(IReadOnlyCollection<string> findings, string expectation)
    {
        if (findings.Count > 0)
        {
            Assert.Fail($"{expectation}, but {findings.Count} finding(s):{Environment.NewLine}{string.Join(Environment.NewLine, findings)}");
        }
    }

    /// <summary>Runs a step, and when it fails says what the page showed, which a locator's failure alone does not.</summary>
    public static async Task ShowingThePageAsync(IPage page, Func<Task> step)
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

/// <summary>
/// The accessibility audit of the top 20 screens (NFR-UX-001, release criterion E3-6): the automated WCAG 2.2 AA rules on
/// each screen in the light and the dark theme, and journeys J1 and J3 completed with the keyboard alone.
/// </summary>
[Collection(ScreenTours.Name)]
public sealed class AccessibilityAuditTests(ScreensFixture fixture)
{
    private static Task Expect(ILocator locator) => Assertions.Expect(locator).ToBeVisibleAsync(new() { Timeout = 30_000 });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_top_20_screens__pass_the_audit(bool dark)
    {
        var look = new Look(Dark: dark);
        var (context, page) = await fixture.SignedInAsync(look);
        await using var _ = context;
        var (anonymousContext, anonymous) = await fixture.AnonymousAsync(look);
        await using var __ = anonymousContext;

        var failures = new List<string>();
        foreach (var screen in TopScreens.Of(fixture))
        {
            var shown = screen.SignedIn ? page : anonymous;
            try
            {
                await TopScreens.OpenAsync(shown, screen);
                await Accessibility.AssertAccessibleAsync(shown, $"{screen.Name} ({(dark ? "dark" : "light")})");
            }
            catch (Exception failure) when (failure is PlaywrightException or Xunit.Sdk.XunitException or TimeoutException)
            {
                failures.Add($"{screen.Name}: {failure.Message}");
            }
        }

        Tours.Report(failures, $"Every one of the top 20 screens meets WCAG 2.2 AA in the {(dark ? "dark" : "light")} theme");
    }

    [Fact]
    public async Task Journey_J1__steps_4_to_7__complete_with_the_keyboard_alone()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("prismrag-keyboard-");
        try
        {
            var file = Path.Combine(folder.FullName, "holidays.txt");
            await File.WriteAllTextAsync(file, "Public holidays are listed on the intranet.", cancellation);
            await using var context = await fixture.Browser.NewContextAsync(new BrowserNewContextOptions { BaseURL = fixture.Address, Locale = "en-GB", ViewportSize = new ViewportSize { Width = 1366, Height = 900 } });
            var page = await context.NewPageAsync();

            // Signing in.
            await page.GotoAsync("/sign-in");
            await KeyboardOnly.TypeAsync(page, page.GetByLabel("Email address"), "the email address", ScreensFixture.Email);
            await KeyboardOnly.TypeAsync(page, page.GetByLabel("Password"), "the password", ApiTestHost.Password);
            await page.Keyboard.PressAsync("Enter");
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = $"Welcome, {ScreensFixture.DisplayName}" }));

            // Step 4: a dataset, and a file added to it.
            await KeyboardOnly.PressAsync(page, page.GetByRole(AriaRole.Link, new() { Name = "Datasets" }), "the datasets link");
            await KeyboardOnly.PressAsync(page, page.GetByRole(AriaRole.Button, new() { Name = "Create dataset" }), "create dataset");
            var dialog = page.GetByRole(AriaRole.Dialog);
            await KeyboardOnly.TypeAsync(page, dialog.GetByRole(AriaRole.Textbox, new() { Name = "Name" }), "the dataset's name", "Holiday rules");
            await KeyboardOnly.PressAsync(page, dialog.GetByRole(AriaRole.Button, new() { Name = "Create" }), "create");
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Holiday rules", Level = 1 }));
            await KeyboardOnly.TabToAsync(page, page.GetByRole(AriaRole.Button, new() { Name = "Choose files" }), "choose files");
            var chooser = await page.RunAndWaitForFileChooserAsync(() => page.Keyboard.PressAsync("Space"));
            await chooser.SetFilesAsync(file);
            var grid = page.GetByRole(AriaRole.Table, new() { Name = "Documents" });
            await Assertions.Expect(grid.GetByText("Succeeded", new() { Exact = true })).ToHaveCountAsync(1, new() { Timeout = 60_000 });

            // Step 5: the document's chunks.
            await KeyboardOnly.PressAsync(page, grid.GetByRole(AriaRole.Link, new() { Name = "holidays.txt" }), "the document");
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Chunks of holidays.txt", Level = 1 }));
            await Expect(page.GetByRole(AriaRole.Region, new() { Name = "Chunks", Exact = true }).GetByText("Public holidays are listed on the intranet."));

            // Step 6: retrieval testing, from the dataset (the browser's Back key).
            await page.GoBackAsync();
            await KeyboardOnly.PressAsync(page, page.GetByRole(AriaRole.Link, new() { Name = "Retrieval test" }), "retrieval test");
            await KeyboardOnly.TypeAsync(page, page.GetByRole(AriaRole.Textbox, new() { Name = "Question" }), "the question", "public holidays");
            await KeyboardOnly.PressAsync(page, page.GetByRole(AriaRole.Button, new() { Name = "Search" }), "search");
            await Expect(page.GetByLabel("Result 1").GetByRole(AriaRole.Link, new() { Name = "holidays.txt" }));

            // Step 7: an assistant on the dataset, asked a question, and its citation opened.
            await KeyboardOnly.PressAsync(page, page.GetByRole(AriaRole.Link, new() { Name = "Chat" }), "the chat link");
            await KeyboardOnly.PressAsync(page, page.GetByRole(AriaRole.Button, new() { Name = "Create assistant" }), "create assistant");
            await KeyboardOnly.TypeAsync(page, page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Textbox, new() { Name = "Name" }), "the assistant's name", "Holiday helper");
            await KeyboardOnly.PressAsync(page, page.GetByRole(AriaRole.Dialog).GetByRole(AriaRole.Button, new() { Name = "Create" }), "create");
            await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Settings of Holiday helper", Level = 1 }));
            var datasets = page.GetByRole(AriaRole.Group, new() { Name = "Datasets" });
            await KeyboardOnly.PressAsync(page, datasets.GetByRole(AriaRole.Checkbox, new() { NameRegex = new Regex("Holiday rules") }), "the dataset's checkbox", "Space");
            await KeyboardOnly.PressAsync(page, page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }), "save");
            await Expect(page.GetByText("The settings are saved."));
            await KeyboardOnly.PressAsync(page, page.GetByRole(AriaRole.Link, new() { Name = "Back to the chat" }), "back to the chat");
            fixture.Script.AnswerStreaming("Public holidays are ", "on the intranet [ID:", "1].");
            await KeyboardOnly.TypeAsync(page, page.GetByRole(AriaRole.Textbox, new() { Name = "Your question" }), "the question", "Where are the public holidays?");
            await page.Keyboard.PressAsync("Enter");
            var messages = page.GetByRole(AriaRole.Region, new() { Name = "Messages" });
            await Tours.ShowingThePageAsync(page, () => Expect(messages.Locator("p", new() { HasTextString = "Public holidays are on the intranet." })));
            await Expect(messages.GetByRole(AriaRole.Button, new() { Name = "Regenerate" }));
            await KeyboardOnly.PressAsync(page, messages.GetByRole(AriaRole.Button, new() { Name = "Source 1: holidays.txt" }), "the citation");
            var viewer = page.GetByRole(AriaRole.Dialog);
            await Expect(viewer.GetByLabel("The cited passage"));
            await page.Keyboard.PressAsync("Escape");
            await Assertions.Expect(viewer).ToBeHiddenAsync();
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Journey_J3__template__greeting__test_run_and_publish__complete_with_the_keyboard_alone()
    {
        var (context, page) = await fixture.SignedInAsync(new Look());
        await using var _ = context;

        // 1. The template.
        await KeyboardOnly.PressAsync(page, page.GetByRole(AriaRole.Link, new() { Name = "Agents" }), "the agents link");
        await KeyboardOnly.PressAsync(page, page.GetByRole(AriaRole.Button, new() { Name = "Start from a template" }), "start from a template");
        var template = page.GetByRole(AriaRole.Group, new() { Name = "Knowledge Q&A" });
        await KeyboardOnly.TypeAsync(page, template.GetByRole(AriaRole.Textbox, new() { Name = "Name of the agent" }), "the agent's name", "Keyboard support agent");
        await KeyboardOnly.PressAsync(page, template.GetByRole(AriaRole.Button, new() { Name = "Use this template" }), "use this template");
        await Expect(Canvas.Node(page, "begin"));

        // 2. The greeting, on Begin, reached with the arrow keys and opened with Enter.
        await KeyboardOnly.TabToAsync(page, Canvas.Surface(page), "the canvas");
        await page.Keyboard.PressAsync("ArrowRight");
        await Assertions.Expect(page.GetByTestId("canvas-status")).ToHaveTextAsync("Begin.");
        await page.Keyboard.PressAsync("Enter");
        await KeyboardOnly.TypeAsync(page, page.GetByRole(AriaRole.Combobox, new() { Name = "Greeting" }), "the greeting", "Hello, how can I help?");
        await page.Keyboard.PressAsync("Tab");
        await Canvas.SavedAsync(page);

        // 4. A test run.
        fixture.Script.AnswerStreaming("Happy ", "to help.");
        await KeyboardOnly.SelectTabAsync(page, "Run");
        var run = page.GetByRole(AriaRole.Region, new() { Name = "Test run" });
        await Expect(run.GetByText("Hello, how can I help?"));
        await KeyboardOnly.TypeAsync(page, run.GetByRole(AriaRole.Textbox, new() { Name = "Message" }), "the message", "Can you help me?");
        await KeyboardOnly.PressAsync(page, run.GetByRole(AriaRole.Button, new() { Name = "Run" }), "run");
        await Expect(run.GetByText("Succeeded", new() { Exact = true }));

        // 5. Version 1.
        await KeyboardOnly.SelectTabAsync(page, "Versions");
        await KeyboardOnly.TypeAsync(page, page.GetByRole(AriaRole.Textbox, new() { Name = "What changed" }), "what changed", "First version");
        await KeyboardOnly.PressAsync(page, page.GetByRole(AriaRole.Button, new() { Name = "Publish" }), "publish");
        await Expect(page.GetByText("Version 1", new() { Exact = true }));
    }
}

/// <summary>
/// The pseudo-localisation build (FR-ADM-013, NFR-UX-006): with the pseudo-language chosen, every string of the top 20
/// screens comes from a resource file, whole. Text outside the brackets is a hard-coded string; a bracketed piece next to
/// other text in one node is a sentence put together from pieces. What the user or the server named is data, not text.
/// </summary>
[Collection(ScreenTours.Name)]
public sealed class PseudoLocalizationTests(ScreensFixture fixture)
{
    /// <summary>Finds, in the page, the visible text and the spoken attributes that are neither a whole resource string nor data.</summary>
    private const string Untranslated = """
        data => {
          const letter = /\p{L}/u;
          // One resource string, whole, which may hold another as a value: it opens at the start and closes at the end only.
          const whole = text => {
            if (!text.startsWith('⟦')) return false;
            let depth = 0;
            for (let index = 0; index < text.length; index++) {
              if (text[index] === '⟦') depth++;
              if (text[index] === '⟧' && --depth === 0 && index !== text.length - 1) return false;
            }
            return depth === 0;
          };
          const isData = text => data.exact.includes(text) || data.patterns.some(pattern => new RegExp(pattern, 'u').test(text));
          const ignored = element => element.closest('script, style, noscript, textarea, [translate="no"], [data-tabster-dummy], .react-flow__attribution');
          const shown = element => { const style = getComputedStyle(element); return style.visibility !== 'hidden' && style.display !== 'none' && element.getClientRects().length > 0; };
          const found = [];
          const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
          for (let node = walker.nextNode(); node; node = walker.nextNode()) {
            const element = node.parentElement;
            const text = node.textContent.trim();
            if (!element || ignored(element) || !shown(element) || !letter.test(text) || whole(text) || isData(text)) continue;
            found.push(text);
          }
          for (const element of document.body.querySelectorAll('[aria-label], [placeholder], [title], [alt]')) {
            if (ignored(element) || !shown(element)) continue;
            for (const name of ['aria-label', 'placeholder', 'title', 'alt']) {
              const value = (element.getAttribute(name) ?? '').trim();
              if (value && letter.test(value) && !whole(value) && !isData(value)) found.push(`${name}="${value}"`);
            }
          }
          if (document.title && !whole(document.title) && !isData(document.title)) found.push(`title: ${document.title}`);
          return [...new Set(found)];
        }
        """;

    /// <summary>What the journeys named, and what the server names: shown as they are, in every language.</summary>
    private static object Data() => new
    {
        exact = new[]
        {
            "Prism-RAG", ScreensFixture.DisplayName, ScreensFixture.Email, ScreensFixture.DatasetName, ScreensFixture.FileName, ScreensFixture.FileText,
            ScreensFixture.AssistantName, ScreensFixture.AgentName, "We open at nine, {{sys.query}}", "First", "Personal",

            // The initials of the assistant's avatar, the instance of the scripted provider, and the provider plugins of the
            // tests by the names their plugins give.
            "HH", "main", "Scripted models (testing)", "Unreachable models (testing)",

            // What the keyboard journeys of this collection name, when xunit's random order runs them first, and the title
            // the server gives a conversation that has none yet (Conversations.Untitled).
            "Holiday rules", "Holiday helper", "holidays.txt", "Keyboard support agent", "First version", "Hello, how can I help?",
            "New conversation",

            // The profile's language choices, each in its own words (Intl.DisplayNames), not in the interface's language.
            "British English", "American English", "Deutsch (Deutschland)", "Français (France)", "Español (España)", "العربية",
        },
        patterns = new[]
        {
            // Model ids, as model@instance@provider, and the ids of providers, plugins, nodes and keys.
            @"^[\w.:-]+(@[\w.:-]+){1,2}$",
            @"^[a-z][a-z0-9]*([._:-][a-z0-9]+)+$",
            @"^(begin|reply|message|agent|retrieval)(_\d+)?$",

            // The agents the browser matrix makes, one for each browser, when it runs first (BrowserMatrixTests).
            @"^Agent in [a-z-]+$",
        },
    };

    [Fact]
    public async Task The_top_20_screens__show_no_string_outside_the_resource_files()
    {
        var look = new Look(Language: "en-XA");
        var (context, page) = await fixture.SignedInAsync(look);
        await using var _ = context;
        var (anonymousContext, anonymous) = await fixture.AnonymousAsync(look);
        await using var __ = anonymousContext;

        var found = new List<string>();
        foreach (var screen in TopScreens.Of(fixture))
        {
            var shown = screen.SignedIn ? page : anonymous;
            await TopScreens.OpenAsync(shown, screen);
            await Assertions.Expect(shown.Locator("html")).ToHaveAttributeAsync("lang", "en-XA");
            var untranslated = await shown.EvaluateAsync<string[]>(Untranslated, Data());
            found.AddRange(untranslated.Select(text => $"{screen.Name}: {text}"));
        }

        Tours.Report(found, "Every string on the top 20 screens comes whole from a resource file");
    }
}

/// <summary>
/// Right-to-left layout (FR-ADM-013): in Arabic the document and the design system turn right to left, the navigation
/// stands on the right, and nothing spills out of the window; visual snapshots of four screens whose content does not
/// change from run to run.
/// </summary>
[Collection(ScreenTours.Name)]
public sealed class RtlLayoutTests(ScreensFixture fixture)
{
    [Fact]
    public async Task In_Arabic__the_top_20_screens_are_laid_out_right_to_left()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await fixture.SetLocaleAsync("ar", cancellation);
        try
        {
            var (context, page) = await fixture.SignedInAsync(new Look());
            await using var _ = context;
            var (anonymousContext, anonymous) = await fixture.AnonymousAsync(new Look(Language: "ar"));
            await using var __ = anonymousContext;

            var problems = new List<string>();
            foreach (var screen in TopScreens.Of(fixture))
            {
                var shown = screen.SignedIn ? page : anonymous;
                await TopScreens.OpenAsync(shown, screen);
                await Assertions.Expect(shown.Locator("html")).ToHaveAttributeAsync("dir", "rtl");
                await Assertions.Expect(shown.Locator("html")).ToHaveAttributeAsync("lang", "ar");
                var layout = await shown.EvaluateAsync<double[]>("""
                    () => {
                      const provider = document.querySelector('.fui-FluentProvider');
                      const nav = document.querySelector('nav[aria-label]');
                      const content = document.querySelector('#content');
                      return [
                        provider?.getAttribute('dir') === 'rtl' ? 1 : 0,
                        nav && content ? nav.getBoundingClientRect().left - content.getBoundingClientRect().left : 1,
                        document.documentElement.scrollWidth - window.innerWidth,
                      ];
                    }
                    """);
                if (layout[0] != 1)
                {
                    problems.Add($"{screen.Name}: the design system is not right to left");
                }

                if (layout[1] <= 0)
                {
                    problems.Add($"{screen.Name}: the navigation is not on the right");
                }

                if (layout[2] > 1)
                {
                    problems.Add($"{screen.Name}: the page is {layout[2]} px wider than the window");
                }

                if (screen.Name is "sign in" or "forgot password" or "profile" or "API keys")
                {
                    problems.AddRange(await Snapshots.MatchAsync(shown, $"rtl-{screen.Name.Replace(' ', '-')}"));
                }
            }

            Tours.Report(problems, "In Arabic every screen is laid out right to left");
        }
        finally
        {
            await fixture.SetLocaleAsync("en-GB", cancellation);
        }
    }
}

/// <summary>
/// Responsiveness (NFR-UX-003): chat and the public pages from 360 px wide, the navigation folded behind a menu button;
/// the management screens from 1,024 px. No page is wider than the window.
/// </summary>
[Collection(ScreenTours.Name)]
public sealed class ResponsiveTests(ScreensFixture fixture)
{
    private static async Task<double> OverflowAsync(IPage page) => await page.EvaluateAsync<double>("() => document.documentElement.scrollWidth - window.innerWidth");

    /// <summary>
    /// The chat page with long labels: a translation, or the wider fonts of another system, makes them longer than the
    /// English ones are here (D-R1-76: 12 px too wide with the fonts of Linux).
    /// </summary>
    [Fact]
    public async Task Chat__fits_360_px_with_the_longer_labels_of_the_pseudo_locale()
    {
        var (context, page) = await fixture.SignedInAsync(new Look(Language: "en-XA", Width: 360, Height: 740));
        await using var _ = context;

        var problems = new List<string>();
        foreach (var path in new[] { "/chat", $"/chat/{fixture.Assistant}" })
        {
            await TopScreens.OpenAsync(page, new Screen(path, path));
            if (await OverflowAsync(page) is > 1 and var overflow)
            {
                var widest = await page.EvaluateAsync<string[]>("() => [...document.querySelectorAll('body *')].filter((e) => e.getBoundingClientRect().right > window.innerWidth + 1).map((e) => `${e.tagName} ${e.className}`.slice(0, 90)).slice(0, 12)");
                problems.Add($"{path} is {overflow} px too wide: {string.Join(" | ", widest)}");
            }
        }

        Tours.Report(problems, "The chat fits a 360 px window in the pseudo-locale");
    }

    [Fact]
    public async Task Chat_and_the_public_pages__work_at_360_px()
    {
        var look = new Look(Width: 360, Height: 740);
        var (context, page) = await fixture.SignedInAsync(look);
        await using var _ = context;

        foreach (var path in new[] { "/chat", $"/chat/{fixture.Assistant}" })
        {
            await TopScreens.OpenAsync(page, new Screen(path, path));
            (await OverflowAsync(page)).Should().BeLessThanOrEqualTo(1, "{0} fits a 360 px window", path);
            await Assertions.Expect(page.GetByRole(AriaRole.Navigation, new() { Name = "Main navigation" })).ToBeHiddenAsync();
        }

        // The menu opens the navigation, and following a link folds it again.
        var menu = page.GetByRole(AriaRole.Button, new() { Name = "Menu" });
        await menu.ClickAsync();
        await Assertions.Expect(menu).ToHaveAttributeAsync("aria-expanded", "true");
        await page.GetByRole(AriaRole.Navigation, new() { Name = "Main navigation" }).GetByRole(AriaRole.Link, new() { Name = "Chat" }).ClickAsync();
        await Assertions.Expect(page.GetByRole(AriaRole.Navigation, new() { Name = "Main navigation" })).ToBeHiddenAsync();

        // A question asked at this width is answered in view.
        await page.GotoAsync($"/chat/{fixture.Assistant}");
        fixture.Script.AnswerStreaming("Twenty-five ", "days.");
        var question = page.GetByRole(AriaRole.Textbox, new() { Name = "Your question" });
        await question.FillAsync("How much leave?");
        await question.PressAsync("Enter");
        await Tours.ShowingThePageAsync(page, () => Assertions.Expect(page.GetByText("Twenty-five days.").First).ToBeInViewportAsync(new() { Timeout = 30_000 }));
        (await OverflowAsync(page)).Should().BeLessThanOrEqualTo(1, "the answer fits a 360 px window");

        var (anonymousContext, anonymous) = await fixture.AnonymousAsync(look);
        await using var __ = anonymousContext;
        foreach (var path in new[] { $"/public/assistants/{fixture.Assistant}?token={Uri.EscapeDataString(fixture.AssistantToken)}", $"/public/agents/{fixture.Agent}?token={Uri.EscapeDataString(fixture.AgentToken)}" })
        {
            await anonymous.GotoAsync(path);
            await Assertions.Expect(anonymous.GetByRole(AriaRole.Heading).First).ToBeVisibleAsync(new() { Timeout = 30_000 });
            await Assertions.Expect(anonymous.GetByRole(AriaRole.Textbox).First).ToBeInViewportAsync();
            (await OverflowAsync(anonymous)).Should().BeLessThanOrEqualTo(1, "the public page fits a 360 px window");
            await Accessibility.AssertAccessibleAsync(anonymous, $"public page at 360 px: {path[..20]}");
        }
    }

    [Fact]
    public async Task The_management_screens__work_at_1024_px()
    {
        var (context, page) = await fixture.SignedInAsync(new Look(Width: 1024, Height: 768));
        await using var _ = context;

        var wide = new List<string>();
        foreach (var screen in TopScreens.Of(fixture).Where(screen => screen.SignedIn))
        {
            await TopScreens.OpenAsync(page, screen);
            await Assertions.Expect(page.GetByRole(AriaRole.Navigation, new() { Name = "Main navigation" })).ToBeVisibleAsync();
            var overflow = await OverflowAsync(page);
            if (overflow > 1)
            {
                wide.Add($"{screen.Name}: {overflow} px too wide");
            }
        }

        Tours.Report(wide, "The management screens fit a 1,024 px window");
    }
}
