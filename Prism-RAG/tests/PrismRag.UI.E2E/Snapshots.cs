using System.Runtime.InteropServices;
using Microsoft.Playwright;

namespace PrismRag.UI.E2E;

/// <summary>
/// Visual snapshots: a screenshot of the page, compared byte for byte with the baseline committed for this platform and
/// browser under <c>tests/PrismRag.UI.E2E/Snapshots/{platform}-{browser}</c>. Fonts and rendering differ between
/// platforms, so each keeps its own baselines; a platform without them records its screenshots under
/// <c>artifacts/ui/snapshots</c> and compares nothing, which the test's output says.
/// </summary>
internal static class Snapshots
{
    /// <summary>The platform and browser a baseline belongs to, such as <c>windows-chromium</c>.</summary>
    public static string Platform(IPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var system = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
        return $"{system}-{page.Context.Browser?.BrowserType.Name ?? "unknown"}";
    }

    /// <summary>Compares the page with its baseline; the differences found, none when it matches or there is no baseline.</summary>
    public static async Task<IReadOnlyList<string>> MatchAsync(IPage page, string name)
    {
        var platform = Platform(page);
        var shot = await page.ScreenshotAsync(new PageScreenshotOptions { FullPage = true, Animations = ScreenshotAnimations.Disabled, Caret = ScreenshotCaret.Hide });
        var actual = Path.Combine(ShellFixture.SolutionRoot(), "artifacts", "ui", "snapshots", platform, $"{name}.png");
        Directory.CreateDirectory(Path.GetDirectoryName(actual)!);
        await File.WriteAllBytesAsync(actual, shot);

        var baseline = Path.Combine(ShellFixture.SolutionRoot(), "tests", "PrismRag.UI.E2E", "Snapshots", platform, $"{name}.png");
        if (!File.Exists(baseline))
        {
            TestContext.Current.SendDiagnosticMessage($"There is no {platform} baseline of {name}; the screenshot is in {actual}. ({RuntimeInformation.OSDescription})");
            return [];
        }

        return (await File.ReadAllBytesAsync(baseline)).AsSpan().SequenceEqual(shot)
            ? []
            : [$"{name} differs from its {platform} baseline: see {actual}"];
    }
}
