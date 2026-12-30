using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Prism.Studio.Plans;
using Xunit;

namespace Prism.Studio.Extensions.Testing;

/// <summary>What TCK-TOOLSOURCE needs of a tool source under test: the source, settings of it that are valid, and what a run gives it.</summary>
public abstract class ToolSourceFixture
{
    /// <summary>The source.</summary>
    public abstract IToolSource Source { get; }

    /// <summary>Settings its schema accepts.</summary>
    public abstract JsonElement ValidSettings { get; }

    /// <summary>The services a run gives it.</summary>
    public virtual IServiceProvider Services => NodeTypeFixture.EmptyServices.Instance;

    /// <summary>The secret the kit gives as every credential it reads: never in a test's result.</summary>
    public string SecretMarker { get; } = "tck-secret-" + Guid.NewGuid().ToString("N");

    /// <summary>A tool of the source with the settings and a descriptor of the kit's.</summary>
    public virtual ToolPlan Plan(JsonElement settings) => new("tool:conformance", "sha256:" + new string('0', 64))
    {
        Source = new ToolSourcePlan(Source.Kind) { Settings = settings },
        Descriptor = new ToolDescriptorPlan
        {
            Name = "conformance_tool",
            Description = "A tool of the conformance kit.",
            ParameterSchema = JsonElement.Parse("""{"type":"object","properties":{"query":{"type":"string"}}}"""),
            Risk = "ReadOnly",
        },
        Credential = "conformance-credential",
    };

    /// <summary>What a run gives the source: its workspace, its run, its agent, and every credential as <see cref="SecretMarker"/>.</summary>
    public ToolActivation Activation() => new(new WorkspaceId("conformance"), Services)
    {
        Run = RunId.New(TimeProvider.System),
        Agent = "conformance-agent",
        ReadCredential = (_, _) => ValueTask.FromResult(SecretMarker),
    };
}

/// <summary>
/// TCK-TOOLSOURCE (T12.2; STU-EXT-2, STU-EXT-4): what every tool source does, Studio's and an extension's alike. Its kind is a name a plan can hold
/// and its settings' schema is an object's; a tool it makes has the plan's name and description, whatever its settings say (the runtime presents
/// it to the model with the plan's parameters, whatever the function declares); a test
/// never returns a secret or more than 2,000 characters of a body; a valid registration has no fault; and each ready-made tool it offers is a tool
/// it can make.
/// </summary>
/// <typeparam name="TFixture">The fixture of the source under test.</typeparam>
public abstract partial class ToolSourceConformanceTests<TFixture>(TFixture fixture)
    where TFixture : ToolSourceFixture
{
    /// <summary>The fixture.</summary>
    protected TFixture Fixture { get; } = fixture;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The kind is a name a plan can hold, and the settings schema is an objects.</summary>
    [Fact]
    public void The_kind__is_a_name_a_plan_can_hold__and_the_settings_schema_is_an_objects()
    {
        Assert.Matches(KindPattern(), Fixture.Source.Kind);
        Assert.Equal(JsonValueKind.Object, Fixture.Source.SettingsSchema.ValueKind);
        Assert.True(!Fixture.Source.SettingsSchema.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() == "object",
            "The settings' schema describes an object.");
    }

    /// <summary>A tool it makes has the plans name and description.</summary>
    [Fact]
    public async Task A_tool_it_makes__has_the_plans_name_and_description()
    {
        var plan = Fixture.Plan(Fixture.ValidSettings);

        var function = await Fixture.Source.CreateAsync(plan, Fixture.Activation(), Ct);

        Assert.Equal(plan.Descriptor.Name, function.Name);
        Assert.Equal(plan.Descriptor.Description, function.Description);
        Assert.Equal(JsonValueKind.Object, function.JsonSchema.ValueKind);
    }

    /// <summary>A test never returns a secret, or more than 2000 characters of a body.</summary>
    [Fact]
    public async Task A_test__never_returns_a_secret__or_more_than_2000_characters_of_a_body()
    {
        var result = await Fixture.Source.TestAsync(Fixture.Plan(Fixture.ValidSettings), Fixture.Activation(), Ct);

        Assert.False(string.IsNullOrWhiteSpace(result.Message), "A test says what happened.");
        Assert.DoesNotContain(Fixture.SecretMarker, result.Message, StringComparison.Ordinal);
        Assert.True(result.Message.Length <= 2_000 + 200, $"A test's message is {result.Message.Length} characters long.");
    }

    /// <summary>A valid registration has no fault.</summary>
    [Fact]
    public void A_valid_registration__has_no_fault()
    {
        var faults = Fixture.Source.Check(Fixture.Plan(Fixture.ValidSettings));

        Assert.True(faults.Count == 0, "The valid settings have faults: " + string.Join("; ", faults));
    }

    /// <summary>Each ready made tool is one it can make.</summary>
    [Fact]
    public async Task Each_ready_made_tool__is_one_it_can_make()
    {
        foreach (var builtin in Fixture.Source.BuiltIns)
        {
            Assert.Matches(SlugPattern(), builtin.Slug);
            var plan = Fixture.Plan(builtin.Settings) with { Descriptor = builtin.Descriptor };
            Assert.Empty(Fixture.Source.Check(plan));
            var function = await Fixture.Source.CreateAsync(plan, Fixture.Activation(), Ct);
            Assert.Equal(builtin.Descriptor.Name, function.Name);
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9_.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex KindPattern();

    [GeneratedRegex("^[a-z][a-z0-9]*(-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();
}
