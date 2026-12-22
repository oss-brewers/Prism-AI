using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Playwright;

namespace PrismRag.UI.E2E;

/// <summary>
/// Visual snapshots: a screenshot of the page, compared pixel by pixel with the baseline committed for this platform and
/// browser under <c>tests/PrismRag.UI.E2E/Snapshots/{platform}-{browser}</c>, a few pixels of smoothing aside. Fonts and rendering differ between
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

        var expected = await File.ReadAllBytesAsync(baseline);
        if (expected.AsSpan().SequenceEqual(shot))
        {
            return [];
        }

        var changed = await ChangedPixelsAsync(page, expected, shot);
        return changed is >= 0 and <= Noise
            ? []
            : [$"{name} differs from its {platform} baseline in {(changed < 0 ? "its size" : changed.ToString(CultureInfo.InvariantCulture) + " pixels")}: see {actual}"];
    }

    /// <summary>
    /// The pixels a screenshot may differ in from its baseline and still match it. Chromium does not always draw the
    /// smoothed corner of a rounded control alike: two corner pixels of a button were seen to differ under load, which a
    /// comparison byte for byte took for a change (D-R1-28). A change of layout, text or colour moves many more.
    /// </summary>
    private const int Noise = 16;

    /// <summary>How many pixels the two images differ in, decoded by the browser; -1 when their sizes differ.</summary>
    private static Task<int> ChangedPixelsAsync(IPage page, byte[] expected, byte[] actual) =>
        page.EvaluateAsync<int>(
            """
            async ([expected, actual]) => {
              const pixels = async base64 => {
                const bytes = Uint8Array.from(atob(base64), character => character.charCodeAt(0));
                const image = await createImageBitmap(new Blob([bytes], { type: 'image/png' }));
                const canvas = new OffscreenCanvas(image.width, image.height);
                const context = canvas.getContext('2d');
                context.drawImage(image, 0, 0);
                return context.getImageData(0, 0, image.width, image.height);
              };
              const [a, b] = [await pixels(expected), await pixels(actual)];
              if (a.width !== b.width || a.height !== b.height) return -1;
              let changed = 0;
              for (let index = 0; index < a.data.length; index += 4) {
                if (a.data[index] !== b.data[index] || a.data[index + 1] !== b.data[index + 1] || a.data[index + 2] !== b.data[index + 2] || a.data[index + 3] !== b.data[index + 3]) changed++;
              }
              return changed;
            }
            """,
            new[] { Convert.ToBase64String(expected), Convert.ToBase64String(actual) });
}
