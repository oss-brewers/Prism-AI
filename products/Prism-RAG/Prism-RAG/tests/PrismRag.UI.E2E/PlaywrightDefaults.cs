using Microsoft.Playwright;

[assembly: AssemblyFixture(typeof(PrismRag.UI.E2E.PlaywrightDefaults))]

namespace PrismRag.UI.E2E;

/// <summary>
/// The bound of a web-first assertion that names none: 30 seconds, not Playwright's 5. An assertion waits for what the page
/// shows and returns as soon as it is there, so the bound only says how long a busy machine may take; at 5 seconds the
/// journeys failed now and then while other builds ran (D-R1-12, D-R1-17). An assertion that names its own bound keeps it.
/// </summary>
public sealed class PlaywrightDefaults
{
    /// <summary>The bound, in milliseconds.</summary>
    public const float ExpectTimeout = 30_000;

    public PlaywrightDefaults() => Assertions.SetDefaultExpectTimeout(ExpectTimeout);
}
