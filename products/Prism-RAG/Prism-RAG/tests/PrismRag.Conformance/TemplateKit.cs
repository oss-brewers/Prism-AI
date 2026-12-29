using System.Text.Json;
using System.Text.Json.Nodes;

namespace PrismRag.Conformance;

/// <summary>A template of a set the kit checks, with the sample its test runs on.</summary>
/// <param name="Name">The template's name in the recorded results.</param>
/// <param name="Target">The test's template: <c>{ "reference", "kind" }</c> or <c>{ "document" }</c>.</param>
/// <param name="Sample">The test's sample: <c>{ "text" }</c> or <c>{ "content", "fileName", "mediaType" }</c>.</param>
/// <param name="StopAfter">The last stage to run, or null for all.</param>
public sealed record TemplateKitCase(string Name, JsonObject Target, JsonObject Sample, string? StopAfter = null);

/// <summary>
/// <c>TCK-TEMPLATE</c> (design document 03, section 6; C4.9): not a port but a set of templates. Each template validates
/// without an error, and its test run on the kit's sample gives the recorded stage results: the stages, how each ended,
/// and what each counted (durations and texts are not compared). The kit speaks to a deployment through two calls, so
/// that it runs against a test host as well as a real one.
/// </summary>
public static class TemplateKit
{
    /// <summary>The recorded result of a case: its stages with their status and counters.</summary>
    public static JsonObject Record(JsonElement answer)
    {
        var stages = new JsonArray();
        foreach (var stage in answer.GetProperty("stages").EnumerateArray())
        {
            var counters = new JsonObject();
            if (stage.TryGetProperty("counters", out var counted) && counted.ValueKind == JsonValueKind.Object)
            {
                foreach (var counter in counted.EnumerateObject().OrderBy(counter => counter.Name, StringComparer.Ordinal))
                {
                    counters[counter.Name] = counter.Value.GetInt64();
                }
            }

            stages.Add(new JsonObject
            {
                ["stage"] = stage.GetProperty("stage").GetString(),
                ["status"] = stage.GetProperty("status").GetString(),
                ["counters"] = counters,
            });
        }

        return new JsonObject { ["stages"] = stages };
    }

    /// <summary>
    /// Runs the kit: answers each case's recorded result and the faults found, none when the set conforms. A case whose
    /// template does not validate, or whose result differs from the recorded one, is a fault.
    /// </summary>
    /// <param name="cases">The set.</param>
    /// <param name="validate">Validates a document: the answer of <c>POST /templates:validate</c>; null for a referenced template.</param>
    /// <param name="test">Tests a case: the answer of <c>POST /templates:test</c>.</param>
    /// <param name="recorded">The recorded results by case name; a case with none is recorded, not compared.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    public static async Task<(JsonObject Results, IReadOnlyList<string> Faults)> RunAsync(
        IReadOnlyList<TemplateKitCase> cases,
        Func<JsonObject, CancellationToken, Task<JsonElement?>> validate,
        Func<JsonObject, CancellationToken, Task<JsonElement>> test,
        JsonObject? recorded,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentNullException.ThrowIfNull(validate);
        ArgumentNullException.ThrowIfNull(test);
        var results = new JsonObject();
        var faults = new List<string>();
        foreach (var kitCase in cases)
        {
            if (kitCase.Target["document"] is JsonObject document && await validate(document, cancellationToken).ConfigureAwait(false) is { } report)
            {
                var errors = report.GetProperty("findings").EnumerateArray().Where(finding => finding.GetProperty("severity").GetString() == "error").ToList();
                if (errors.Count > 0)
                {
                    faults.Add($"{kitCase.Name}: it does not validate: {string.Join("; ", errors.Select(error => $"{error.GetProperty("code").GetString()} at {error.GetProperty("pointer").GetString()}"))}.");
                    continue;
                }
            }

            var request = new JsonObject { ["template"] = kitCase.Target.DeepClone(), ["sample"] = kitCase.Sample.DeepClone() };
            if (kitCase.StopAfter is { } last)
            {
                request["stopAfter"] = last;
            }

            var result = Record(await test(request, cancellationToken).ConfigureAwait(false));
            results[kitCase.Name] = result;
            if (recorded?[kitCase.Name] is { } expected && !JsonNode.DeepEquals(expected, result))
            {
                faults.Add($"{kitCase.Name}: its test gives {result.ToJsonString()}, not the recorded {expected.ToJsonString()}.");
            }
        }

        return (results, faults);
    }
}
