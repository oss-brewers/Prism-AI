using System.Reflection;
using System.Text.Json;

namespace Prism.Studio.Testing;

/// <summary>The fixtures Studio's own tests use, for a plugin's or an integrator's tests (T12.1): the canvases of <c>tests/fixtures/canvases</c>, one
/// of each kind and shape, with the plan a canvas compiles to where the fixtures hold it, and the hand-written agent plans of <c>tests/fixtures/plans</c>.
/// The attacher of a bare Agent Framework workflow, <c>PlainAttacher</c>, stays in <c>PrismAI.Studio.Nodes</c>: this package references Abstractions
/// alone (design 01, section 3, rule 11).</summary>
public static class StudioFixtures
{
    private const string CanvasPrefix = "Prism.Studio.Testing.Canvases.";
    private const string PlanPrefix = "Prism.Studio.Testing.Plans.";

    private static readonly Assembly Self = typeof(StudioFixtures).Assembly;

    /// <summary>The names of the fixture canvases, such as <c>agent-support</c> or <c>flow-triage</c>.</summary>
    public static IReadOnlyList<string> Canvases { get; } = Names(CanvasPrefix, ".json", ".plan.json", ".canonical.json", ".templates.json");

    /// <summary>The names of the hand-written agent plans, such as <c>minimal</c> or <c>tools</c>.</summary>
    public static IReadOnlyList<string> Plans { get; } = Names(PlanPrefix, ".json");

    /// <summary>A fixture canvas's document, as its file holds it.</summary>
    public static JsonElement Canvas(string name) => Read(CanvasPrefix + name + ".json");

    /// <summary>The plan a canvas compiles to, when the fixtures hold one.</summary>
    public static JsonElement? CompiledPlan(string canvas) => Self.GetManifestResourceInfo(CanvasPrefix + canvas + ".plan.json") is null ? null : Read(CanvasPrefix + canvas + ".plan.json");

    /// <summary>A hand-written agent plan.</summary>
    public static JsonElement Plan(string name) => Read(PlanPrefix + name + ".json");

    private static JsonElement Read(string resource)
    {
        using var stream = Self.GetManifestResourceStream(resource) ?? throw new ArgumentException($"There is no fixture '{resource}'.", nameof(resource));
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.Clone();
    }

    // A canvas's companions (its compiled plan, its canonical form, a context layer's committed templates) are not canvases.
    private static string[] Names(string prefix, string suffix, params string[] exclude) =>
        [.. Self.GetManifestResourceNames()
            .Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && n.EndsWith(suffix, StringComparison.Ordinal)
                && !exclude.Any(e => n.EndsWith(e, StringComparison.Ordinal)))
            .Select(n => n[prefix.Length..^suffix.Length])
            .Order(StringComparer.Ordinal)];
}
