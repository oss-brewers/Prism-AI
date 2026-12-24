using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Prism.Agents.Runs;

namespace Prism.Agents.Cli;

/// <summary>The rebuilt request of a step, for <c>trace --step --content</c>: read through WP-8.3's <see cref="IRunReader.ReconstructStepAsync"/>,
/// which checks <c>runs.read_content</c> and audits the reconstruction, and printed with its gaps.</summary>
internal static class TraceReconstruction
{
    public static async Task<object?> ReadAsync(IRunReader reader, ClaimsPrincipal caller, RunId run, int step, CancellationToken ct) =>
        await reader.ReconstructStepAsync(caller, run, step, ct);

    public static JsonNode? Json(object reconstruction) => JsonSerializer.SerializeToNode((StepReconstruction)reconstruction, AIJsonUtilities.DefaultOptions);

    public static IEnumerable<string> Text(object reconstruction)
    {
        var r = (StepReconstruction)reconstruction;
        yield return string.Create(CultureInfo.InvariantCulture, $"Request of step {r.Step}, rebuilt {(r.IsExact ? "exactly" : "with gaps")}:");
        if (r.Instructions is { } instructions)
        {
            yield return $"  instructions: {instructions}";
        }

        foreach (var message in r.Messages)
        {
            yield return $"  {message.Role}: {message.Text}";
        }

        yield return $"  tools: {string.Join(", ", r.Tools.Select(t => t.Name))}";
        foreach (var gap in r.Gaps)
        {
            yield return $"  gap in {gap.Part}: {gap.Reason}";
        }
    }
}
