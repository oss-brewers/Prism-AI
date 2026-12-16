using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Plugins.Nodes;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.UI.E2E;

/// <summary>The API host on a port serving the built web client, with the agent canvas's node types enabled.</summary>
public sealed class CanvasFixture : IAsyncLifetime
{
    private const string Email = "canvas-admin@example.com";

    private readonly PostgresFixture _server = new();
    private ApiTestHost? _host;
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private PrismRagClient? _session;

    public ScriptedCompletions Script { get; } = new() { ScriptRetrieval = false };

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public IBrowser Browser => _browser ?? throw new InvalidOperationException("The browser was not started.");

    /// <summary>The administrator's session, through which a test creates its agents.</summary>
    public PrismRagClient Session => _session ?? throw new InvalidOperationException("The host was not started.");

    public async ValueTask InitializeAsync()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await _server.InitializeAsync();
        var settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
        {
            ["PrismRag:Plugins:Load:Enabled:6"] = NodesPlugin.PluginId,
        };
        _host = await ApiTestHost.StartAsync(
            _server,
            new ApiTestHostOptions
            {
                OnPort = true,
                WebRoot = ShellFixture.WebRoot(),
                Settings = settings,
                Plugins = [.. ScriptedCompletions.Plugins, typeof(NodesPlugin).Assembly],
                Configure = Script.Configure,
            },
            cancellation);
        using (var anonymous = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, MaxRetries = 0 }))
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Administrator" }, cancellationToken: cancellation);
        }

        _session = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, MaxRetries = 0 });
        await _session.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: cancellation);
        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
    }

    /// <summary>Creates a blank conversational agent: its draft holds Begin alone.</summary>
    public async Task<string> CreateAgentAsync(string name, CancellationToken cancellation)
    {
        using var created = await Session.Http.PostAsJsonAsync(new Uri("api/v1/agents", UriKind.Relative), new { name }, cancellation);
        created.EnsureSuccessStatusCode();
        return (await created.Content.ReadFromJsonAsync<JsonElement>(cancellation)).GetProperty("id").GetString()!;
    }

    /// <summary>Replaces an agent's draft with a canvas.</summary>
    public async Task SaveDraftAsync(string agent, JsonObject canvas, CancellationToken cancellation)
    {
        using var draft = await Session.Http.GetAsync(new Uri($"api/v1/agents/{agent}/draft", UriKind.Relative), cancellation);
        draft.EnsureSuccessStatusCode();
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri($"api/v1/agents/{agent}/draft", UriKind.Relative)) { Content = JsonContent.Create(new { canvas }) };
        request.Headers.IfMatch.Add(draft.Headers.ETag!);
        using var saved = await Session.Http.SendAsync(request, cancellation);
        saved.EnsureSuccessStatusCode();
    }

    /// <summary>A browser signed in as the administrator, on the home page.</summary>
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
    }
}

/// <summary>What the canvas journeys share: finding nodes and edges, configuring a node, waiting for the save.</summary>
internal static class Canvas
{
    public static ILocator Node(IPage page, string id) => page.Locator($".react-flow__node[data-id=\"{id}\"]");

    public static ILocator Nodes(IPage page) => page.Locator(".react-flow__node");

    public static ILocator Edges(IPage page) => page.Locator(".react-flow__edge");

    public static ILocator Surface(IPage page) => page.GetByTestId("flow-canvas");

    /// <summary>Zooms the canvas to fit: it renders only the nodes in view, and a count of them wants them all.</summary>
    public static Task FitAsync(IPage page) => page.GetByRole(AriaRole.Button, new() { Name = "Zoom to fit" }).ClickAsync();

    /// <summary>Waits until a node stands still: the canvas animates its zoom to fit, during which a node moves on screen.</summary>
    public static async Task SettledAsync(IPage page, string id)
    {
        LocatorBoundingBoxResult? last = null;
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var box = await Node(page, id).BoundingBoxAsync();
            if (box is not null && last is not null && box.X == last.X && box.Y == last.Y && box.Width == last.Width)
            {
                return;
            }

            last = box;
            await page.WaitForTimeoutAsync(100);
        }
    }

    /// <summary>Draws an edge with the pointer: pressed on the output handle, moved in steps, released on the input.</summary>
    public static async Task ConnectAsync(IPage page, string from, string to)
    {
        var source = (await Node(page, from).Locator(".react-flow__handle-right").BoundingBoxAsync())!;
        var target = (await Node(page, to).Locator(".react-flow__handle-left").BoundingBoxAsync())!;
        await page.Mouse.MoveAsync(source.X + (source.Width / 2), source.Y + (source.Height / 2));
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(target.X + (target.Width / 2), target.Y + (target.Height / 2), new() { Steps = 12 });
        await page.Mouse.UpAsync();
    }

    public static Task SavedAsync(IPage page) =>
        Assertions.Expect(page.GetByRole(AriaRole.Toolbar, new() { Name = "Canvas actions" }).GetByText("All changes saved")).ToBeVisibleAsync(new() { Timeout = 15_000 });

    /// <summary>Opens a node's configuration and gives its Text field a value, which the field commits when it loses focus.</summary>
    public static async Task SetTextAsync(IPage page, string text)
    {
        var field = page.GetByRole(AriaRole.Combobox, new() { Name = "Text" });
        await field.FillAsync(text);
        await page.Keyboard.PressAsync("Tab");
    }

    public static async Task OpenAsync(IPage page, string agent)
    {
        await page.GotoAsync($"/agents/{agent}");
        await Assertions.Expect(Node(page, "begin")).ToBeVisibleAsync(new() { Timeout = 15_000 });
    }

    /// <summary>Publishes the draft from the versions panel, and waits for its version.</summary>
    public static async Task PublishAsync(IPage page, string notes)
    {
        await page.GetByRole(AriaRole.Tab, new() { Name = "Versions" }).ClickAsync();
        await page.GetByRole(AriaRole.Textbox, new() { Name = "What changed" }).FillAsync(notes);
        await page.GetByRole(AriaRole.Button, new() { Name = "Publish" }).ClickAsync();
        await Assertions.Expect(page.GetByText("Version 1", new() { Exact = true })).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Assertions.Expect(page.GetByText(notes, new() { Exact = true })).ToBeVisibleAsync();
    }
}

/// <summary>
/// Editing an agent on its canvas in a browser (FR-AGT-001, 003, 004): five nodes built with the pointer, and five with
/// the keyboard alone, saved as the person works, there again after a reload, and published.
/// </summary>
public sealed class CanvasEditingTests(CanvasFixture fixture) : IClassFixture<CanvasFixture>
{
    [Fact]
    public async Task A_five_node_agent__built_with_the_pointer__is_saved__reloaded__and_published()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var agent = await fixture.CreateAgentAsync("Pointer agent", cancellation);
        var (context, page) = await fixture.SignInAsync();
        await using var _ = context;
        await Canvas.OpenAsync(page, agent);

        // Four Message nodes from the palette, unconnected, then arranged so that each can be reached.
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Connect a new node from the selected one" }).UncheckAsync();
        var palette = page.GetByRole(AriaRole.Region, new() { Name = "Add a node" });
        for (var count = 0; count < 4; count++)
        {
            await palette.GetByRole(AriaRole.Button, new() { Name = "Message", Exact = true }).ClickAsync();
        }

        await Assertions.Expect(Canvas.Nodes(page)).ToHaveCountAsync(5);
        await page.GetByRole(AriaRole.Button, new() { Name = "Arrange" }).ClickAsync();
        await Canvas.SettledAsync(page, "message_4");

        string[] chain = ["begin", "message", "message_2", "message_3", "message_4"];
        for (var index = 1; index < chain.Length; index++)
        {
            await Canvas.ConnectAsync(page, chain[index - 1], chain[index]);
            await Assertions.Expect(Canvas.Edges(page)).ToHaveCountAsync(index);
        }

        foreach (var id in chain.Skip(1))
        {
            await Canvas.Node(page, id).DblClickAsync();
            await Canvas.SetTextAsync(page, $"Hello from {id}");
        }

        await Canvas.SavedAsync(page);
        await page.ReloadAsync();
        await Assertions.Expect(Canvas.Node(page, "begin")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Canvas.FitAsync(page);
        await Assertions.Expect(Canvas.Nodes(page)).ToHaveCountAsync(5);
        await Assertions.Expect(Canvas.Edges(page)).ToHaveCountAsync(4);
        await Assertions.Expect(Canvas.Node(page, "message_4")).ToContainTextAsync("text: Hello from message_4");
        await Canvas.PublishAsync(page, "Five greetings");
    }

    [Fact]
    public async Task A_five_node_agent__built_with_the_keyboard_alone__is_saved__reloaded__and_published()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var agent = await fixture.CreateAgentAsync("Keyboard agent", cancellation);
        var (context, page) = await fixture.SignInAsync();
        await using var _ = context;
        await Canvas.OpenAsync(page, agent);

        // The arrow keys focus Begin; each Message added from the palette follows the node in focus.
        await Canvas.Surface(page).FocusAsync();
        await page.Keyboard.PressAsync("ArrowRight");
        await Assertions.Expect(page.GetByTestId("canvas-status")).ToHaveTextAsync("Begin.");
        var message = page.GetByRole(AriaRole.Region, new() { Name = "Add a node" }).GetByRole(AriaRole.Button, new() { Name = "Message", Exact = true });
        for (var count = 0; count < 4; count++)
        {
            await message.FocusAsync();
            await page.Keyboard.PressAsync("Enter");
        }

        await page.GetByRole(AriaRole.Button, new() { Name = "Zoom to fit" }).FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(Canvas.Nodes(page)).ToHaveCountAsync(5);
        await Assertions.Expect(Canvas.Edges(page)).ToHaveCountAsync(4);

        // Each Message, from the last back to the first: Enter opens its configuration.
        for (var index = 4; index >= 1; index--)
        {
            await Canvas.Surface(page).FocusAsync();
            await page.Keyboard.PressAsync("Enter");
            await Canvas.SetTextAsync(page, $"Step {index}");
            await Canvas.Surface(page).FocusAsync();
            await page.Keyboard.PressAsync("ArrowLeft");
        }

        await Canvas.SavedAsync(page);
        await page.ReloadAsync();
        await Assertions.Expect(Canvas.Node(page, "begin")).ToBeVisibleAsync(new() { Timeout = 15_000 });
        await Canvas.FitAsync(page);
        await Assertions.Expect(Canvas.Edges(page)).ToHaveCountAsync(4);
        await Assertions.Expect(Canvas.Node(page, "message")).ToContainTextAsync("text: Step 1");
        await Canvas.PublishAsync(page, "Four steps");
    }
}

/// <summary>
/// The canvas at the size NFR-PERF-020 names: 100 nodes and 150 edges open within two seconds, and a node is dragged and
/// the canvas panned at 30 frames a second or more.
/// </summary>
public sealed class CanvasPerformanceTests(CanvasFixture fixture) : IClassFixture<CanvasFixture>
{
    /// <summary>A canvas of Begin and 99 Message nodes on a grid, chained, with 51 edges more that skip one node.</summary>
    private static JsonObject LargeCanvas()
    {
        var nodes = new JsonArray { new JsonObject { ["id"] = "begin", ["type"] = "begin", ["config"] = new JsonObject() } };
        var layout = new JsonObject { ["begin"] = new JsonObject { ["x"] = 0, ["y"] = 0 } };
        for (var index = 1; index < 100; index++)
        {
            nodes.Add(new JsonObject { ["id"] = $"n{index}", ["type"] = "message", ["config"] = new JsonObject { ["text"] = $"Step {index}" } });
            layout[$"n{index}"] = new JsonObject { ["x"] = index % 10 * 320, ["y"] = index / 10 * 160 };
        }

        string Id(int index) => index == 0 ? "begin" : $"n{index}";
        var edges = new JsonArray();
        for (var index = 0; index < 99; index++)
        {
            edges.Add(new JsonObject { ["from"] = Id(index), ["to"] = Id(index + 1) });
        }

        for (var index = 1; index <= 51; index++)
        {
            edges.Add(new JsonObject { ["from"] = Id(index), ["to"] = Id(index + 2) });
        }

        return new JsonObject { ["schemaVersion"] = "1.0", ["kind"] = "agent", ["nodes"] = nodes, ["edges"] = edges, ["layout"] = layout };
    }

    // Counts the frames painted while an action runs: the rate the page kept up.
    private static async Task<double> FramesPerSecondAsync(IPage page, Func<Task> action)
    {
        await page.EvaluateAsync("() => { window.__frames = 0; window.__counting = true; window.__started = performance.now(); const tick = () => { if (window.__counting) { window.__frames++; requestAnimationFrame(tick); } }; requestAnimationFrame(tick); }");
        await action();
        return await page.EvaluateAsync<double>("() => { window.__counting = false; return window.__frames / ((performance.now() - window.__started) / 1000); }");
    }

    [Fact]
    public async Task A_canvas_of_100_nodes_and_150_edges__opens_within_two_seconds__and_drags_and_pans_at_30_frames_a_second()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var agent = await fixture.CreateAgentAsync("Large agent", cancellation);
        await fixture.SaveDraftAsync(agent, LargeCanvas(), cancellation);
        var (context, page) = await fixture.SignInAsync();
        await using var _ = context;

        // Each measure is the median of five after one that warms the browser and the host up, so that a moment when
        // another process holds the machine does not decide it (D-R1-15).
        var opened = await MedianAsync(async () =>
        {
            await page.GotoAsync($"/agents/{agent}");
            return await (await page.WaitForFunctionAsync(
                "() => document.querySelectorAll('.react-flow__node').length >= 100 && document.querySelectorAll('.react-flow__edge').length >= 150 ? performance.now() : false",
                null,
                new() { Timeout = 30_000, PollingInterval = 16 })).JsonValueAsync<double>();
        });
        opened.Median.Should().BeLessThanOrEqualTo(2000, "100 nodes and 150 edges open within two seconds (NFR-PERF-020; the openings took {0} ms)", opened.All);

        var drag = await MedianAsync(async () =>
        {
            var box = (await Canvas.Node(page, "n45").BoundingBoxAsync())!;
            return await FramesPerSecondAsync(page, async () =>
            {
                await page.Mouse.MoveAsync(box.X + 40, box.Y + 10);
                await page.Mouse.DownAsync();
                for (var step = 1; step <= 60; step++)
                {
                    await page.Mouse.MoveAsync(box.X + 40 + step * 3, box.Y + 10 + step);
                }

                await page.Mouse.UpAsync();
            });
        });
        drag.Median.Should().BeGreaterThanOrEqualTo(30, "a node is dragged at 30 frames a second or more (the drags ran at {0})", drag.All);

        var pan = await MedianAsync(async () =>
        {
            var pane = (await page.Locator(".react-flow__pane").BoundingBoxAsync())!;
            return await FramesPerSecondAsync(page, async () =>
            {
                await page.Mouse.MoveAsync(pane.X + 8, pane.Y + pane.Height - 8);
                await page.Mouse.DownAsync();
                for (var step = 1; step <= 60; step++)
                {
                    await page.Mouse.MoveAsync(pane.X + 8 + step * 4, pane.Y + pane.Height - 8 - step * 2);
                }

                await page.Mouse.UpAsync();
            });
        });
        pan.Median.Should().BeGreaterThanOrEqualTo(30, "the canvas is panned at 30 frames a second or more (the pans ran at {0})", pan.All);
    }

    /// <summary>Runs a measure once to warm up, then five times, and gives the median of the five and all five.</summary>
    private static async Task<(double Median, string All)> MedianAsync(Func<Task<double>> measure)
    {
        const int Measured = 5;
        await measure();
        var values = new List<double>();
        for (var run = 0; run < Measured; run++)
        {
            values.Add(await measure());
        }

        return (values.Order().ElementAt(Measured / 2), string.Join(", ", values.Select(value => value.ToString("0", CultureInfo.InvariantCulture))));
    }
}

/// <summary>
/// The canvas for a person who uses the keyboard and a screen reader (NFR-UX-001): the editor passes the accessibility
/// audit, and a node is added, connected, configured and deleted without a pointer.
/// </summary>
public sealed class CanvasAccessibilityTests(CanvasFixture fixture) : IClassFixture<CanvasFixture>
{
    [Fact]
    public async Task The_editor_passes_the_audit__and_a_node_is_added__connected__configured_and_deleted_with_the_keyboard()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var agent = await fixture.CreateAgentAsync("Accessible agent", cancellation);
        var (context, page) = await fixture.SignInAsync();
        await using var _ = context;
        await Canvas.OpenAsync(page, agent);
        await Accessibility.AssertAccessibleAsync(page, "agent canvas");

        // Add: two Message nodes after Begin, the second after the first.
        await Canvas.Surface(page).FocusAsync();
        await page.Keyboard.PressAsync("ArrowRight");
        var message = page.GetByRole(AriaRole.Region, new() { Name = "Add a node" }).GetByRole(AriaRole.Button, new() { Name = "Message", Exact = true });
        await message.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(Canvas.Edges(page)).ToHaveCountAsync(2);

        // Connect: Begin to the second Message, with the connect mode.
        await Canvas.Surface(page).FocusAsync();
        await page.Keyboard.PressAsync("ArrowLeft");
        await page.Keyboard.PressAsync("ArrowLeft");
        await page.Keyboard.PressAsync("c");
        await Assertions.Expect(page.GetByTestId("canvas-status")).ToContainTextAsync("Connecting from Begin.");
        await page.Keyboard.PressAsync("ArrowRight");
        await page.Keyboard.PressAsync("ArrowRight");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.GetByTestId("canvas-status")).ToHaveTextAsync("Connected Begin to Message.");
        await Assertions.Expect(Canvas.Edges(page)).ToHaveCountAsync(3);

        // Configure: Enter opens the configuration of the node in focus.
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.GetByRole(AriaRole.Region, new() { Name = "Configuration of Message" })).ToBeVisibleAsync();
        await Canvas.SetTextAsync(page, "Thanks.");
        await Assertions.Expect(Canvas.Node(page, "message_2")).ToContainTextAsync("text: Thanks.");
        await Accessibility.AssertAccessibleAsync(page, "agent canvas with a node configured");

        // Delete: the first Message, with its two edges.
        await Canvas.Surface(page).FocusAsync();
        await page.Keyboard.PressAsync("ArrowLeft");
        await page.Keyboard.PressAsync("Delete");

        // Only what is in view is in the page, so the whole canvas is brought into view before its nodes are counted.
        await page.GetByRole(AriaRole.Button, new() { Name = "Fit the canvas to the window" }).ClickAsync();
        await Assertions.Expect(Canvas.Nodes(page)).ToHaveCountAsync(2);
        await Assertions.Expect(Canvas.Edges(page)).ToHaveCountAsync(1);
        await Canvas.SavedAsync(page);
    }

    [Fact]
    public async Task After_a_deletion__the_view_goes_to_the_next_node__and_not_to_an_empty_place()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var agent = await fixture.CreateAgentAsync("Zoomed agent", cancellation);
        var (context, page) = await fixture.SignInAsync();
        await using var _ = context;
        await Canvas.OpenAsync(page, agent);
        await Canvas.Surface(page).FocusAsync();
        await page.Keyboard.PressAsync("ArrowRight");
        var message = page.GetByRole(AriaRole.Region, new() { Name = "Add a node" }).GetByRole(AriaRole.Button, new() { Name = "Message", Exact = true });
        await message.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Enter");
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.GetByTestId("canvas-status")).ToContainTextAsync("Message");

        // So close that a node fills the view and its neighbours are out of it.
        for (var step = 0; step < 8; step++)
        {
            await page.GetByRole(AriaRole.Button, new() { Name = "Zoom in" }).ClickAsync(new() { Force = true });
        }

        // The view is on its way to the node when it is deleted (D-R1-92).
        await Canvas.Surface(page).FocusAsync();
        await page.Keyboard.PressAsync("ArrowLeft");
        await page.Keyboard.PressAsync("Delete");

        await Assertions.Expect(page.Locator(".react-flow__node.selected")).ToBeInViewportAsync(new() { Ratio = 0.5f, Timeout = 10_000 });
    }
}
