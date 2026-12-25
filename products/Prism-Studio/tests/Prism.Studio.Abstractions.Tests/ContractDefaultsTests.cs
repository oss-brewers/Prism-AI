using System.Collections;
using System.Reflection;
using System.Text.Json;
using Prism.Studio.Planes;

namespace Prism.Studio.Abstractions.Tests;

/// <summary>The contracts a plane, an extension or validation exchanges are records that are safe to construct with only what they require:
/// no collection is ever null, and the documented defaults hold (L01, section 7).</summary>
public sealed class ContractDefaultsTests
{
    private static readonly string[] Namespaces = ["Prism.Studio.Planes", "Prism.Studio.Extensions", "Prism.Studio.Canvas", "Prism.Studio.Canvas.Validation"];

    public static TheoryData<string> Contracts()
    {
        var data = new TheoryData<string>();
        foreach (var type in typeof(IPlane).Assembly.GetExportedTypes()
                     .Where(t => t is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false } && Namespaces.Contains(t.Namespace) && !typeof(Exception).IsAssignableFrom(t)
                                 && t.GetMethod("<Clone>$") is not null)
                     .OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            data.Add(type.FullName!);
        }

        return data;
    }

    private static object? Sample(Type type) => type switch
    {
        _ when type == typeof(string) => "x",
        _ when type == typeof(Uri) => new Uri("https://example.test/"),
        _ when type == typeof(WorkspaceId) => new WorkspaceId("acme"),
        _ when type == typeof(RunId) => new RunId("run_1"),
        _ when type == typeof(JsonElement) => JsonElement.Parse("{}"),
        _ when type.IsEnum => Enum.GetValues(type).GetValue(0),
        _ when type.IsValueType => Activator.CreateInstance(type),
        _ when type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>) => Array.CreateInstance(type.GetGenericArguments()[0], 0),
        _ => null,
    };

    private static object Create(Type type)
    {
        var constructor = type.GetConstructors().Where(c => c.GetParameters().All(p => p.ParameterType != type)).OrderBy(c => c.GetParameters().Length).First();
        var instance = constructor.Invoke([.. constructor.GetParameters().Select(p => Sample(p.ParameterType))]);
        foreach (var required in type.GetProperties().Where(p => p.GetCustomAttribute<System.Runtime.CompilerServices.RequiredMemberAttribute>() is not null
                                                                  || p.GetCustomAttributes().Any(a => a.GetType().Name == "RequiredMemberAttribute")))
        {
            required.SetValue(instance, Sample(required.PropertyType));
        }

        return instance;
    }

    [Theory]
    [MemberData(nameof(Contracts))]
    public void A_contract_constructed_with_what_it_requires_has_no_null_collection(string name)
    {
        var type = typeof(IPlane).Assembly.GetType(name)!;
        var instance = Create(type);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
        {
            var value = property.GetValue(instance);
            if (property.PropertyType != typeof(string) && typeof(IEnumerable).IsAssignableFrom(property.PropertyType)
                && Nullable(property) is false)
            {
                value.Should().NotBeNull($"{type.Name}.{property.Name} is a collection that is not nullable");
            }
        }

        // A record equals its copy, and prints its name.
        var clone = type.GetMethod("<Clone>$")!.Invoke(instance, null);
        clone.Should().Be(instance);
        instance.ToString().Should().StartWith(type.Name);
    }

    private static bool Nullable(PropertyInfo property) =>
        new NullabilityInfoContext().Create(property).ReadState == NullabilityState.Nullable;

    [Fact]
    public void The_documented_defaults_hold()
    {
        new AgentToolPolicy().MaxRisk.Should().Be("Destructive");
        new AgentMcpServer("docs", new Uri("https://mcp.test/")).DefaultRisk.Should().Be("Destructive");
        new AgentApprovalRule("tool:x").Mode.Should().Be("RequireApproval");
        new ApprovalQuery().Limit.Should().Be(100);
        new AuditQuery().Limit.Should().Be(100);
        new AuditQuery().FromSequence.Should().Be(1);
        new UsageQueryRequest { From = DateTimeOffset.UnixEpoch, To = DateTimeOffset.UnixEpoch }.PageSize.Should().Be(100);
        new UsageRecordView("id", "Chat", "c", "m").Outcome.Should().Be("Succeeded");
        new ErasureReport("prism-x").Completed.Should().BeTrue();
        new OperationRef("prism-x", "op").State.Should().Be("Pending");
    }
}

/// <summary>The guards and registrations of the extension and plane types.</summary>
public sealed class ExtensionAndPlaneGuardTests
{
    private sealed class Tools : Prism.Studio.Extensions.IToolSource
    {
        public string Kind => "test";

        public System.Text.Json.JsonElement SettingsSchema => default;

        public ValueTask<Microsoft.Extensions.AI.AIFunction> CreateAsync(Prism.Studio.Plans.ToolPlan tool, Prism.Studio.Extensions.ToolActivation activation, CancellationToken ct) =>
            throw new NotSupportedException();

        public ValueTask<Prism.Studio.Extensions.ToolTestResult> TestAsync(Prism.Studio.Plans.ToolPlan tool, Prism.Studio.Extensions.ToolActivation activation, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    [Fact]
    public void A_plugin_builder_needs_the_services_and_registers_what_it_adds()
    {
        FluentActions.Invoking(() => new Prism.Studio.Extensions.StudioPluginBuilder(null!)).Should().Throw<ArgumentNullException>();
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        new Prism.Studio.Extensions.StudioPluginBuilder(services).AddToolSource<Tools>().Services.Should().BeSameAs(services);
        services.Should().ContainSingle(d => d.ServiceType == typeof(Prism.Studio.Extensions.IToolSource) && d.ImplementationType == typeof(Tools));
    }

    [Fact]
    public void A_plane_exception_needs_its_error_and_takes_its_message()
    {
        FluentActions.Invoking(() => new PlaneException(null!)).Should().Throw<ArgumentNullException>();
        var error = StudioErrors.Create(StudioErrors.PlaneUnavailable, "down");
        var inner = new TimeoutException();
        var exception = new PlaneConflictException(error, inner);
        exception.Message.Should().Be("down");
        exception.InnerException.Should().BeSameAs(inner);
        exception.Error.Should().BeSameAs(error);
    }

    [Theory]
    [InlineData("node\"quoted")]
    [InlineData("back\\slash")]
    [InlineData("tab\there")]
    public void An_inline_name_hashes_the_node_identifiers_json_form(string nodeId)
    {
        var name = Prism.Studio.Artefacts.ArtefactNames.Inline("support", "triage", nodeId);
        Prism.Studio.Artefacts.ArtefactNames.IsValidName(name).Should().BeTrue();
        name.Should().NotBe(Prism.Studio.Artefacts.ArtefactNames.Inline("support", "triage", nodeId + "x"));
    }
}

/// <summary>The rest of the extension points' registrations and defaults, and the corners of the schema validator and the canonical form.</summary>
public sealed class ExtensionDefaultsTests
{
    private sealed class Guard : Prism.Studio.Extensions.IGuardrailFactory
    {
        public string Id => "x";

        public string DisplayName => "X";

        public System.Text.Json.JsonElement SettingsSchema => default;

        public IReadOnlyList<string> Stages => ["input"];

        public object Create(System.Text.Json.JsonElement settings, Prism.Studio.Extensions.GuardrailActivation activation) => new();
    }

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed class TemplateSource : Prism.Studio.Extensions.ISolutionTemplateSource
    {
        public IReadOnlyList<Prism.Studio.Extensions.SolutionTemplate> Templates => [];
    }

    [Fact]
    public void A_plugin_adds_guardrails_and_templates()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        new Prism.Studio.Extensions.StudioPluginBuilder(services).AddGuardrail<Guard>().AddTemplates<TemplateSource>();
        services.Select(d => d.ServiceType).Should().Contain([typeof(Prism.Studio.Extensions.IGuardrailFactory), typeof(Prism.Studio.Extensions.ISolutionTemplateSource)]);
    }

    [Fact]
    public void An_activation_has_its_defaults()
    {
        var services = new NoServices();
        var guardrail = new Prism.Studio.Extensions.GuardrailActivation(new WorkspaceId("acme"), services);
        guardrail.OnFinding.Should().Be("block");
        guardrail.Id.Should().BeNull();
        guardrail.OutputSchema.Should().BeNull();
        (guardrail with { Id = "pii.mask@1", OutputSchema = System.Text.Json.JsonElement.Parse("{}") }).Id.Should().Be("pii.mask@1");
        new Prism.Studio.Extensions.ToolActivation(new WorkspaceId("acme"), services) { Agent = "a" }.Agent.Should().Be("a");
    }

    [Fact]
    public void The_validator_names_a_constant_a_maximum_and_every_kind()
    {
        var root = System.Text.Json.JsonElement.Parse("""{ "type": "object", "properties": { "c": { "const": "x" }, "m": { "type": "number", "maximum": 1 }, "s": { "type": "string" } } }""");
        var errors = Plans.PlanSchema.Validate(root, System.Text.Json.JsonElement.Parse("""{ "c": "y", "m": 2, "s": true }"""));
        errors.Select(e => e.Message).Should().Equal("must be \"x\"", "must be at most 1", "must be string; it is a boolean");
        foreach (var (value, kind) in new[] { ("1", "a number"), ("{}", "an object"), ("\"t\"", "a string") })
        {
            Plans.PlanSchema.Validate(System.Text.Json.JsonElement.Parse("""{ "type": "boolean" }"""), System.Text.Json.JsonElement.Parse(value)).Single().Message.Should().EndWith(kind);
        }

        Plans.PlanSchema.Validate(System.Text.Json.JsonElement.Parse("""{ "type": "array" }"""), System.Text.Json.JsonElement.Parse("null")).Single().Message.Should().EndWith("null");
    }

    [Fact]
    public void A_null_value_and_a_document_without_arrays_are_canonical()
    {
        Canvas.Canonical.Text(new System.Text.Json.Nodes.JsonArray(System.Text.Json.Nodes.JsonValue.Create(System.Text.Json.JsonElement.Parse("null")))).Should().Be("[null]");
        Canvas.Canonical.Text(System.Text.Json.Nodes.JsonNode.Parse("""{ "nodes": "none", "edges": 1 }"""), Canvas.CanonicalForm.CanvasDocument).Should().Be("""{"edges":1,"nodes":"none"}""");
    }
}
