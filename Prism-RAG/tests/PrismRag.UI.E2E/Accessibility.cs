using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace PrismRag.UI.E2E;

/// <summary>The accessibility audit of the browser journeys.</summary>
internal static class Accessibility
{
    /// <summary>The rules the audit applies: WCAG 2.2 levels A and AA, and the earlier versions they include (NFR-UX-001).</summary>
    private static readonly AxeRunOptions _audit = new() { RunOnly = new RunOnlyOptions { Type = "tag", Values = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"] } };

    /// <summary>
    /// The audit leaves out the focus guards of the design system's focus manager (Tabster): hidden elements it puts
    /// around a focus group only to pass focus on, never to hold it, which the hidden-focus rule cannot tell apart.
    /// </summary>
    private static readonly AxeRunContext _audited = new() { Exclude = [new AxeSelector("[data-tabster-dummy]")] };

    /// <summary>
    /// Audits the page once its animations have finished: a dialog that is still fading in has text of too little
    /// contrast for the moment, which a person never reads.
    /// </summary>
    public static async Task AssertAccessibleAsync(IPage page, string where)
    {
        await page.WaitForFunctionAsync("() => document.getAnimations().every(animation => animation.playState !== 'running')");
        var result = await page.RunAxe(_audited, _audit);
        result.Violations.Select(violation => $"{violation.Id}: {violation.Help} ({string.Join(", ", violation.Nodes.Select(node => node.Target?.ToString()))})")
            .Should().BeEmpty("the {0} page meets WCAG 2.2 AA", where);
    }
}
