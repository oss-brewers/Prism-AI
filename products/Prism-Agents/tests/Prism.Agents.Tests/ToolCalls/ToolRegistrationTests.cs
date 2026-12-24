using System.ComponentModel;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Tools;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.1: a tool is registered as a delegate, a method or an <see cref="AIFunction"/> (design 06, section 1; TOOL-1, TOOL-7): its
/// schema is generated from the signature, a <see cref="ToolContext"/> parameter is bound by the pipeline and left out of the schema, and the
/// definition refuses a duplicate name and a schema that is not an object's. A provider's tools join the set as it describes them.</summary>
[Trait("Category", "Unit")]
public sealed class ToolRegistrationTests
{
    [Fact]
    public void A_delegate_registers_with_its_name_description_and_schema()
    {
        var definition = Definition.Agents.Support().AddTool([Description("Finds an order by its number.")] ([Description("The order number.")] string number) => $"order {number}", ToolRisk.ReadOnly).Build();

        var tool = definition.Tools.Should().ContainSingle().Which;
        tool.Descriptor.Description.Should().Be("Finds an order by its number.");
        tool.Descriptor.ParameterSchema.GetProperty("properties").GetProperty("number").GetProperty("type").GetString().Should().Be("string");
        tool.Descriptor.ParameterSchema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).Should().Equal("number");
        tool.Function.Name.Should().Be(tool.Descriptor.Name);
    }

    [Fact]
    public void A_method_registers_under_its_name()
    {
        var definition = Definition.Agents.Support().AddTool(Refund, ToolRisk.Destructive, t => t.Timeout = TimeSpan.FromSeconds(20)).Build();

        var tool = definition.Tools.Single();
        (tool.Name, tool.Descriptor.Risk, tool.Descriptor.Timeout).Should().Be((nameof(Refund), ToolRisk.Destructive, TimeSpan.FromSeconds(20)));
        tool.Descriptor.ParameterSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().Equal("number", "amount");
        tool.Descriptor.ParameterSchema.GetProperty("properties").GetProperty("amount").GetProperty("type").GetString().Should().Be("number");
    }

    [Fact]
    public void An_AIFunction_registers_with_its_own_schema()
    {
        var schema = """{"type":"object","properties":{"id":{"type":"string","minLength":3}},"required":["id"]}""";
        var definition = Definition.Agents.Support().AddTool(Definition.Agents.WithSchema("lookup", schema), ToolRisk.ReadOnly, t => t.Retry = ToolRetryPolicy.None).Build();

        var tool = definition.Tools.Single();
        JsonElement.DeepEquals(tool.Descriptor.ParameterSchema, JsonElement.Parse(schema)).Should().BeTrue();
        tool.Descriptor.Retry.Should().Be(ToolRetryPolicy.None);
    }

    [Fact]
    public void A_ToolContext_parameter_is_not_in_the_schema()
    {
        var definition = Definition.Agents.Support().AddTool((ToolContext context, string number) => $"{context.Run}:{number}", ToolRisk.ReadOnly).Build();
        var schema = definition.Tools.Single().Descriptor.ParameterSchema;

        schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().Equal("number");
        schema.GetRawText().Should().NotContainEquivalentOf("context");
        var made = ToolFunctions.Create((ToolContext context) => context.CallId, "whoami");
        made.JsonSchema.GetProperty("properties").EnumerateObject().Should().BeEmpty("the model cannot see or supply the context");
    }

    [Fact]
    public async Task A_ToolContext_parameter_is_refused_outside_the_pipeline()
    {
        var made = ToolFunctions.Create((ToolContext context) => context.CallId, "whoami");

        var direct = () => made.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?> { ["context"] = "forged" }), TestContext.Current.CancellationToken).AsTask();

        (await direct.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*bound by the tool pipeline*");
    }

    [Fact]
    public void A_duplicate_name_is_refused()
    {
        var build = () => Definition.Agents.Support().AddTool(Definition.Agents.FindOrder, ToolRisk.ReadOnly).AddTool(Definition.Agents.FindOrder, ToolRisk.StateChanging).Build();

        var error = build.Should().Throw<AgentConfigurationException>().Which.Errors.Should().ContainSingle().Which;
        (error.Code, error.Setting).Should().Be((AgentErrorCodes.ToolInvalid, "Tools[find_order]"));
    }

    [Theory]
    [InlineData("""{"type":"string"}""")]
    [InlineData("""[1,2]""")]
    public void A_schema_that_is_not_an_object_is_refused(string schema)
    {
        var build = () => Definition.Agents.Support().AddTool(Definition.Agents.WithSchema("lookup", schema), ToolRisk.ReadOnly).Build();

        var error = build.Should().Throw<AgentConfigurationException>().Which.Errors.Should().ContainSingle().Which;
        (error.Code, error.Setting).Should().Be((AgentErrorCodes.ToolInvalid, "Tools[lookup].ParameterSchema"));
    }

    [Fact]
    public void A_providers_tools_join_the_set_as_it_describes_them()
    {
        var provider = new PackageProvider();

        var all = Definition.Agents.Support().AddTools(provider).Build();
        var some = Definition.Agents.Support().AddTools(provider, "weather").Build();

        all.Tools.Select(t => (t.Name, t.Descriptor.Risk)).Should().Equal(("weather", ToolRisk.ReadOnly), ("send_mail", ToolRisk.Destructive));
        all.Tools[0].Function.JsonSchema.GetProperty("properties").GetProperty("city").GetProperty("type").GetString().Should().Be("string");
        some.Tools.Select(t => t.Name).Should().Equal("weather");
        provider.Created.Should().Be(0, "a provider creates its functions for a run, not when the agent is built");
    }

    [Fact]
    public void A_provider_that_cannot_describe_or_lacks_a_named_tool_is_refused()
    {
        var unknown = () => Definition.Agents.Support().AddTools(new PackageProvider(), "teleport").Build();
        var broken = () => Definition.Agents.Support().AddTools(new PackageProvider { Broken = true }).Build();

        unknown.Should().Throw<AgentConfigurationException>().Which.Errors.Single().Message.Should().Contain("has no tool 'teleport'");
        broken.Should().Throw<AgentConfigurationException>().Which.Errors.Single().Setting.Should().Be("Tools[package]");
    }

    [Fact]
    public async Task A_providers_stand_in_function_is_never_invoked_itself()
    {
        var definition = Definition.Agents.Support().AddTools(new PackageProvider()).Build();

        var invoke = () => definition.Tools[0].Function.InvokeAsync(new AIFunctionArguments(), TestContext.Current.CancellationToken).AsTask();

        (await invoke.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*invoked by the tool pipeline*");
    }

    [Description("Refunds an order.")]
    private static string Refund(string number, decimal amount) => $"refunded {amount} on {number}";

    /// <summary>A tool package: two tools it describes, and the functions it creates for a run.</summary>
    internal sealed class PackageProvider : IToolProvider
    {
        public string Name => "package";

        public bool Broken { get; init; }

        public int Created { get; private set; }

        public List<ToolActivationContext> Activations { get; } = [];

        public IReadOnlyList<ToolDescriptor> Describe() => Broken ? throw new InvalidOperationException("no catalogue") :
        [
            new ToolDescriptor
            {
                Name = "weather",
                Description = "The weather in a city.",
                ParameterSchema = JsonElement.Parse("""{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}"""),
                Risk = ToolRisk.ReadOnly,
            },
            new ToolDescriptor { Name = "send_mail", Description = "Sends a mail.", ParameterSchema = JsonElement.Parse("""{"type":"object"}"""), Risk = ToolRisk.Destructive },
        ];

        public ValueTask<IReadOnlyList<AIFunction>> CreateToolsAsync(ToolActivationContext context, CancellationToken ct)
        {
            Created++;
            Activations.Add(context);
            return ValueTask.FromResult<IReadOnlyList<AIFunction>>(
            [
                ToolFunctions.Create((string city, ToolContext tool) => $"sunny in {city} for {tool.User?.Id.ToString() ?? "anonymous"}", "weather"),
                ToolFunctions.Create(() => "sent", "send_mail"),
            ]);
        }
    }
}
