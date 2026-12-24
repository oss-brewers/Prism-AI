using System.Diagnostics;
using Microsoft.Playwright;

namespace PrismRag.UI.E2E;

/// <summary>
/// NFR-PERF-021: the web client is interactive within 5 seconds of a first visit with a cold cache, and within 1.5
/// seconds of a later one, over a 10 Mbit/s connection. Chromium emulates the link (10 Mbit/s each way and 40 ms of
/// latency); interactive is the sign-in form's email field accepting input. A later visit takes the hashed assets from
/// the cache, as the host serves them as immutable.
/// </summary>
[Collection(ScreenTours.Name)]
public sealed class WebInitialLoadTests(ScreensFixture fixture)
{
    /// <summary>10 Mbit/s, in the bytes a second that the DevTools protocol expects.</summary>
    private const double TenMegabitsPerSecond = 10_000_000 / 8.0;

    [Fact]
    public async Task The_sign_in_page__is_interactive_within_5_s_cold__and_within_1_5_s_warm__at_10_Mbit_s()
    {
        await using var context = await fixture.Browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var devTools = await context.NewCDPSessionAsync(page);
        await devTools.SendAsync("Network.enable");
        await devTools.SendAsync("Network.emulateNetworkConditions", new Dictionary<string, object>
        {
            ["offline"] = false,
            ["latency"] = 40,
            ["downloadThroughput"] = TenMegabitsPerSecond,
            ["uploadThroughput"] = TenMegabitsPerSecond,
        });

        var cold = await InteractiveAfterAsync(page);
        var warm = await InteractiveAfterAsync(page);
        TestContext.Current.TestOutputHelper?.WriteLine($"Interactive after {cold.TotalMilliseconds:F0} ms cold and {warm.TotalMilliseconds:F0} ms warm.");

        cold.Should().BeLessThan(TimeSpan.FromSeconds(5), "NFR-PERF-021 asks for the first visit to be interactive within five seconds");
        warm.Should().BeLessThan(TimeSpan.FromSeconds(1.5), "NFR-PERF-021 asks for a later visit to be interactive within 1.5 seconds");
    }

    /// <summary>The time from asking for the sign-in page to its email field accepting input.</summary>
    private async Task<TimeSpan> InteractiveAfterAsync(IPage page)
    {
        var clock = Stopwatch.StartNew();
        await page.GotoAsync($"{fixture.Address}/sign-in", new() { WaitUntil = WaitUntilState.Commit });
        await Assertions.Expect(page.GetByLabel("Email address")).ToBeEditableAsync(new() { Timeout = 30_000 });
        clock.Stop();
        return clock.Elapsed;
    }
}
