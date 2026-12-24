using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Testing;
using Prism.Gateway;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.11: structured output (design 04, section 9.1; AGT-7). Native mode asks with the schema and returns the typed value; validated
/// mode puts the schema in the instructions and repairs an invalid answer in another step; the repair limit ends the run with
/// <c>output.invalid</c>; a route with a model that does not declare structured output falls to validated mode. On both paths.</summary>
[Trait("Category", "Component")]
public sealed class StructuredOutputTests
{
    private static readonly JsonElement Schema = JsonElement.Parse("""
        {"type":"object","properties":{"order":{"type":"string"},"refunded":{"type":"boolean"}},"required":["order","refunded"]}
        """);

    public static TheoryData<bool> Paths => [false, true];

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task Native_mode_returns_the_typed_value(bool streaming)
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("""{"order":"42","refunded":false}""")], a => a.WithOutput("resolution", Schema, OutputMode.Native));
        var cursor = await rig.StartAsync();

        var completion = RunEndReasonTests.Completion((await rig.RunAsync(cursor, streaming: streaming)).Last());

        completion.Reason.Should().Be(RunEndReason.Completed);
        var format = rig.Model.Requests.Single().Options!.ResponseFormat.Should().BeOfType<ChatResponseFormatJson>().Which;
        (format.SchemaName, JsonElement.DeepEquals(format.Schema!.Value, Schema)).Should().Be(("resolution", true));
        var value = (await rig.RecordAsync(cursor)).StructuredOutput!.Value.Deserialize<Resolution>(JsonSerializerOptions.Web);
        value.Should().Be(new Resolution("42", false));
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task Validated_mode_repairs_an_invalid_answer(bool streaming)
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 was not refunded."), ScriptedSteps.Answer("```json\n{\"order\":\"42\",\"refunded\":false}\n```")],
            a => a.WithOutput("resolution", Schema, OutputMode.Validated));
        var cursor = await rig.StartAsync();

        var completion = RunEndReasonTests.Completion((await rig.RunAsync(cursor, streaming: streaming)).Last());

        completion.Reason.Should().Be(RunEndReason.Completed);
        completion.StructuredOutput!.Value.GetProperty("order").GetString().Should().Be("42");
        var first = rig.Model.Requests[0];
        first.Options!.ResponseFormat.Should().BeNull("validated mode asks in the instructions");
        first.Options.Instructions.Should().Contain("JSON schema").And.Contain("\"refunded\"");
        rig.Model.Requests[1].LastUserText.Should().StartWith("Your answer does not match the JSON schema of 'resolution'").And.Contain("Reply with the corrected JSON alone");
        (await rig.RecordAsync(cursor)).StepCount.Should().Be(2, "the repair is another step");
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task The_repair_limit_ends_the_run_with_output_invalid(bool streaming)
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("not json"), ScriptedSteps.Answer("""{"order":42}"""), ScriptedSteps.Answer("unused")],
            a => a.WithOutput("resolution", Schema, OutputMode.Validated).WithLimits(l => l with { MaxOutputRepairs = 1 }));
        var cursor = await rig.StartAsync();

        var completion = RunEndReasonTests.Completion((await rig.RunAsync(cursor, streaming: streaming)).Last());

        (completion.Status, completion.Reason, completion.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.OutputInvalid, AgentErrorCodes.OutputInvalid));
        rig.Model.Calls.Should().Be(2, "one answer and one repair");
        var run = await rig.RecordAsync(cursor);
        run.Output.Should().Be("""{"order":42}""", "the last answer is in the result");
        run.Error!.Message.Should().Contain("refunded").And.Contain("order");
    }

    // The integration pass of 2026-12-24 (third): the schema's pattern is checked, so an answer whose field breaks it is repaired.
    [Theory]
    [MemberData(nameof(Paths))]
    public async Task An_answer_whose_field_breaks_the_schemas_pattern_is_repaired(bool streaming)
    {
        var schema = JsonElement.Parse("""{"type":"object","properties":{"order":{"type":"string","pattern":"^ORD-[0-9]+$"}},"required":["order"]}""");
        await using var rig = await RigAsync([ScriptedSteps.Answer("""{"order":"42"}"""), ScriptedSteps.Answer("""{"order":"ORD-42"}""")],
            a => a.WithOutput("resolution", schema, OutputMode.Validated));
        var cursor = await rig.StartAsync();

        var completion = RunEndReasonTests.Completion((await rig.RunAsync(cursor, streaming: streaming)).Last());

        completion.Reason.Should().Be(RunEndReason.Completed);
        completion.StructuredOutput!.Value.GetProperty("order").GetString().Should().Be("ORD-42");
        rig.Model.Requests[1].LastUserText.Should().Contain("'/order' must match the pattern /^ORD-[0-9]+$/");
    }

    [Fact]
    public async Task A_run_that_resumes_counts_the_repairs_it_asked_for()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("not json"), ScriptedSteps.Answer("still not json"), ScriptedSteps.Answer("unused")],
            a => a.WithOutput("resolution", Schema, OutputMode.Validated).WithLimits(l => l with { MaxOutputRepairs = 1 }));
        var cursor = await rig.StartAsync();

        (await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct)).Should().BeOfType<StepOutcome.Continue>();
        var completion = RunEndReasonTests.Completion(await rig.Stepper().AdvanceAsync(cursor.Next(), new TestSegment(), Ct));

        completion.Reason.Should().Be(RunEndReason.OutputInvalid, "a new stepper reads the repair it asked for from the session");
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task A_model_without_schema_support_falls_to_validated_mode(bool streaming)
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], a => a.UseModel("scripted/plain").WithOutput("resolution", Schema, OutputMode.Native), h => h
            .WithModels(p => p.AddChatModel("plain", capabilities: ModelCapabilities.Tools | ModelCapabilities.Streaming).Enqueue(ScriptedSteps.Answer("""{"order":"42","refunded":true}""")))
            .WithServices(s => s.Decorate(new TenantRouteCatalogue())));
        var cursor = await rig.StartAsync();

        var completion = RunEndReasonTests.Completion((await rig.RunAsync(cursor, streaming: streaming)).Last());

        completion.Reason.Should().Be(RunEndReason.Completed);
        var request = rig.Host.Model("plain").Requests.Single();
        request.Options!.ResponseFormat.Should().BeNull("the model cannot take a schema");
        request.Options.Instructions.Should().Contain("JSON schema");
        completion.StructuredOutput!.Value.GetProperty("refunded").GetBoolean().Should().BeTrue("the answer is still validated");
    }

    internal sealed record Resolution(string Order, bool Refunded);

    /// <summary>The catalogue as a tenant's route can differ from the one the host checked at start: the first resolution, the host's start-up
    /// check, sees every model declare structured output; every later one sees the models as they are.</summary>
    internal sealed class TenantRouteCatalogue
    {
        private int _resolved;

        public IModelCatalogue Wrap(IModelCatalogue inner) => new Catalogue(inner, this);

        private sealed class Catalogue(IModelCatalogue inner, TenantRouteCatalogue owner) : IModelCatalogue
        {
            public ValueTask<ModelDescriptor> DescribeAsync(string tenant, ModelRef model, CancellationToken cancellationToken) => inner.DescribeAsync(tenant, model, cancellationToken);

            public ValueTask<IReadOnlyList<ModelDescriptor>> ListModelsAsync(string tenant, string connection, CancellationToken cancellationToken) => inner.ListModelsAsync(tenant, connection, cancellationToken);

            public async ValueTask<ResolvedRoute> ResolveAsync(string tenant, ModelTarget target, IReadOnlyList<ModelRef> fallbacks, CancellationToken cancellationToken)
            {
                var route = await inner.ResolveAsync(tenant, target, fallbacks, cancellationToken);
                return Interlocked.Increment(ref owner._resolved) == 1
                    ? new ResolvedRoute([.. route.Models.Select(m => m with { Capabilities = m.Capabilities | ModelCapabilities.StructuredOutput })])
                    : route;
            }

            public ITokenCounter GetTokenCounter(ModelDescriptor model) => inner.GetTokenCounter(model);

            public decimal? EstimateCost(ModelDescriptor model, long inputTokens, long outputTokens) => inner.EstimateCost(model, inputTokens, outputTokens);
        }
    }
}

internal static class CatalogueDecoration
{
    public static void Decorate(this IServiceCollection services, StructuredOutputTests.TenantRouteCatalogue catalogue)
    {
        var registered = services.Last(d => d.ServiceType == typeof(IModelCatalogue));
        services.Replace(ServiceDescriptor.Singleton(sp => catalogue.Wrap((IModelCatalogue)(registered.ImplementationFactory?.Invoke(sp)
            ?? registered.ImplementationInstance ?? ActivatorUtilities.CreateInstance(sp, registered.ImplementationType!)))));
    }
}
