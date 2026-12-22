using Microsoft.Playwright;

namespace PrismRag.UI.E2E;

/// <summary>
/// Moving through a page as a person without a pointer does: Tab, and Shift+Tab, until the control has focus, then the
/// keys that use it. A control that Tab never reaches fails the test, which is how a broken focus order shows.
/// </summary>
internal static class KeyboardOnly
{
    /// <summary>The most Tab presses to reach a control: the navigation, a canvas's nodes and edges, and a busy page together hold fewer.</summary>
    private const int Limit = 300;

    /// <summary>Presses Tab until the control, or a control inside it, has focus.</summary>
    public static async Task TabToAsync(IPage page, ILocator target, string what)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(target);
        await Assertions.Expect(target).ToBeVisibleAsync(new() { Timeout = 30_000 });
        var seen = new List<string>();
        for (var press = 0; press < Limit; press++)
        {
            // The control is found again before each check: a page that draws again once its data arrives replaces the
            // element, and a handle taken before that pointed at one Tab could no longer reach.
            if (await target.EvaluateAsync<bool>("element => element === document.activeElement || element.contains(document.activeElement)"))
            {
                return;
            }

            await page.Keyboard.PressAsync("Tab");
            seen.Add(await page.EvaluateAsync<string>("() => { const e = document.activeElement; return e ? `${e.tagName.toLowerCase()} ${e.getAttribute('aria-label') ?? e.textContent?.trim().slice(0, 40) ?? ''}` : 'none'; }"));
        }

        throw new InvalidOperationException($"Tab did not reach {what} in {Limit} presses. Focus went through: {string.Join(" | ", seen.Distinct().Take(60))}");
    }

    /// <summary>
    /// Selects a tab as the tabs pattern has it: Tab reaches the tab list once, at its selected tab, and the arrow keys
    /// move between its tabs, each selected as it takes focus.
    /// </summary>
    public static async Task SelectTabAsync(IPage page, string name)
    {
        ArgumentNullException.ThrowIfNull(page);
        var tab = page.GetByRole(AriaRole.Tab, new() { Name = name, Exact = true });
        var list = page.GetByRole(AriaRole.Tablist).Filter(new() { Has = tab });
        await TabToAsync(page, list, $"the tab list of {name}");
        for (var press = 0; press < 12; press++)
        {
            if (await tab.EvaluateAsync<bool>("element => element === document.activeElement"))
            {
                await page.Keyboard.PressAsync("Enter");
                return;
            }

            await page.Keyboard.PressAsync("ArrowRight");
        }

        throw new InvalidOperationException($"The arrow keys did not reach the tab {name}.");
    }

    /// <summary>Tabs to a control and presses a key on it, Enter by default.</summary>
    public static async Task PressAsync(IPage page, ILocator target, string what, string key = "Enter")
    {
        await TabToAsync(page, target, what);
        await page.Keyboard.PressAsync(key);
    }

    /// <summary>Tabs to a text field, clears it and types into it.</summary>
    public static async Task TypeAsync(IPage page, ILocator target, string what, string text)
    {
        await TabToAsync(page, target, what);
        await page.Keyboard.PressAsync("Control+A");
        await page.Keyboard.PressAsync("Delete");
        await page.Keyboard.TypeAsync(text);
    }
}
