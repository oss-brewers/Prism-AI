using Microsoft.Extensions.AI;
using Prism.Agents.Configuration;
using Prism.Agents.Models;

namespace Prism.Agents.Tests.Diagnostics;

/// <summary>WP-8.1 and WP-8.3: the settings of <c>Prism:Agents:Telemetry</c> are validated with their keys, and the parameters a step's manifest
/// records name every setting of the call that is set, and a value that is not a plain one by its type only.</summary>
[Trait("Category", "Unit")]
public sealed class TelemetryOptionsTests
{
    [Fact]
    public void The_telemetry_settings_are_validated_with_their_keys()
    {
        TelemetryOptionsValidator.Collect(new TelemetryOptions(), TelemetryOptionsValidator.Section).Should().BeEmpty();
        TelemetryOptionsValidator.Collect(null, TelemetryOptionsValidator.Section).Should().ContainSingle().Which.Setting.Should().Be("Prism:Agents:Telemetry");
        TelemetryOptionsValidator.Collect(new TelemetryOptions { ResumeMode = (TelemetryResumeMode)7 }, TelemetryOptionsValidator.Section)
            .Should().ContainSingle().Which.Setting.Should().Be("Prism:Agents:Telemetry:ResumeMode");
        PrismAgentsOptionsValidator.Collect(new PrismAgentsOptions { Telemetry = new TelemetryOptions { ResumeMode = (TelemetryResumeMode)7 } })
            .Should().Contain(e => e.Setting == "Prism:Agents:Telemetry:ResumeMode");
        (new TelemetryOptions().CaptureContent, new TelemetryOptions().MetricsByTenant, new TelemetryOptions().ResumeMode).Should().Be((false, false, TelemetryResumeMode.Continue));
    }

    [Fact]
    public void The_parameters_of_a_call_name_every_setting_that_is_set()
    {
        var options = new ChatOptions
        {
            Temperature = 0.5f,
            TopP = 0.9f,
            TopK = 40,
            MaxOutputTokens = 512,
            FrequencyPenalty = 0.1f,
            PresencePenalty = 0.2f,
            Seed = 7,
            StopSequences = ["END"],
            ModelId = "helper",
            ResponseFormat = ChatResponseFormat.ForJsonSchema(System.Text.Json.JsonElement.Parse("""{"type":"object"}"""), "answer"),
            ToolMode = ChatToolMode.RequireSpecific("find_order"),
            AllowMultipleToolCalls = false,
            AdditionalProperties = new AdditionalPropertiesDictionary { ["effort"] = "high", ["cache"] = true, ["budget"] = 3, ["odd"] = new Uri("https://example.org") },
        };

        var parameters = RequestManifestParts.Parameters(options);

        (parameters.GetProperty("temperature").GetSingle(), parameters.GetProperty("top_k").GetInt32(), parameters.GetProperty("max_output_tokens").GetInt32(),
            parameters.GetProperty("seed").GetInt64()).Should().Be((0.5f, 40, 512, 7L));
        parameters.GetProperty("stop_sequences")[0].GetString().Should().Be("END");
        parameters.GetProperty("response_format").GetProperty("type").GetString().Should().Be("json_schema");
        parameters.GetProperty("tool_mode").GetString().Should().Be("required:find_order");
        parameters.GetProperty("allow_multiple_tool_calls").GetBoolean().Should().BeFalse();
        var additional = parameters.GetProperty("additional");
        (additional.GetProperty("effort").GetString(), additional.GetProperty("cache").GetBoolean(), additional.GetProperty("budget").GetInt32(), additional.GetProperty("odd").GetString())
            .Should().Be(("high", true, 3, "Uri"));

        RequestManifestParts.Parameters(new ChatOptions { ResponseFormat = ChatResponseFormat.Json, ToolMode = ChatToolMode.None }).GetProperty("tool_mode").GetString().Should().Be("none");
        RequestManifestParts.Parameters(new ChatOptions { ResponseFormat = ChatResponseFormat.Text, ToolMode = ChatToolMode.Auto }).GetProperty("response_format").GetString().Should().Be("text");
        RequestManifestParts.Parameters(new ChatOptions { ResponseFormat = ChatResponseFormat.Json, ToolMode = ChatToolMode.RequireAny }).GetProperty("tool_mode").GetString().Should().Be("required");
        RequestManifestParts.Sha256(null).Should().Be(RequestManifestParts.Sha256(string.Empty));
    }
}
