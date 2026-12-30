using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Prism.Agents;
using Prism.Agents.Guardrails;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;
using Xunit;

namespace Prism.Studio.Extensions.Testing;

/// <summary>What TCK-GUARDRAIL needs of a guardrail under test: its factory, settings of it that are valid, and a text it allows.</summary>
public abstract class GuardrailFixture
{
    /// <summary>The factory.</summary>
    public abstract IGuardrailFactory Factory { get; }

    /// <summary>Settings its schema accepts.</summary>
    public abstract JsonElement ValidSettings { get; }

    /// <summary>A text the guardrail, with the valid settings, lets through unchanged.</summary>
    public virtual string AllowedText => "What are the opening hours of the library on Saturday?";

    /// <summary>The services an agent's run gives it.</summary>
    public virtual IServiceProvider Services => NodeTypeFixture.EmptyServices.Instance;

    /// <summary>The JSON Schema of the agent's declared output, for a guardrail that checks the answer against it.</summary>
    public virtual JsonElement? OutputSchema => null;
}

/// <summary>
/// TCK-GUARDRAIL (T12.2; STU-EXT-2, STU-EXT-4): what every guardrail does, Studio's and an extension's alike. Its identifier is one a plan can name,
/// with a display name and an object's settings schema; it names the stages it guards, each one of <c>input</c>, <c>toolCall</c> and <c>output</c>;
/// for each, what it makes is the guardrail of Prism-Agents of that stage, which answers to the identifier the activation gives; and it lets an
/// ordinary text through at each of its stages.
/// </summary>
/// <typeparam name="TFixture">The fixture of the guardrail under test.</typeparam>
public abstract partial class GuardrailConformanceTests<TFixture>(TFixture fixture)
    where TFixture : GuardrailFixture
{
    private static readonly TenantId Tenant = new("conformance");

    private static readonly Prism.Agents.RunId Run = new("run_conformance");

    private static readonly string[] KnownStages = ["input", "toolCall", "output"];

    /// <summary>The fixture.</summary>
    protected TFixture Fixture { get; } = fixture;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The identifier is one a plan can name, with a display name and an objects settings schema.</summary>
    [Fact]
    public void The_identifier__is_one_a_plan_can_name__with_a_display_name_and_an_objects_settings_schema()
    {
        Assert.Matches(IdPattern(), Fixture.Factory.Id);
        Assert.False(string.IsNullOrWhiteSpace(Fixture.Factory.DisplayName));
        Assert.Equal(JsonValueKind.Object, Fixture.Factory.SettingsSchema.ValueKind);
    }

    /// <summary>It names the stages it guards each one a plan knows.</summary>
    [Fact]
    public void It_names_the_stages_it_guards__each_one_a_plan_knows()
    {
        Assert.NotEmpty(Fixture.Factory.Stages);
        Assert.All(Fixture.Factory.Stages, stage => Assert.Contains(stage, KnownStages));
        Assert.Equal(Fixture.Factory.Stages.Count, Fixture.Factory.Stages.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>For each stage it makes the guardrail of that stage, answering to the activations identifier.</summary>
    [Fact]
    public void For_each_stage__it_makes_the_guardrail_of_that_stage__answering_to_the_activations_identifier()
    {
        foreach (var stage in Fixture.Factory.Stages)
        {
            var made = Make(stage);
            var id = stage switch
            {
                "input" => Assert.IsAssignableFrom<IInputGuardrail>(made).Id,
                "toolCall" => Assert.IsAssignableFrom<IToolCallGuardrail>(made).Id,
                _ => Assert.IsAssignableFrom<IOutputGuardrail>(made).Id,
            };
            Assert.Equal($"{Fixture.Factory.Id}@tck", id);
        }
    }

    /// <summary>It lets an ordinary text through at each of its stages.</summary>
    [Fact]
    public async Task It_lets_an_ordinary_text_through_at_each_of_its_stages()
    {
        foreach (var stage in Fixture.Factory.Stages)
        {
            var made = Make(stage);
            var verdict = stage switch
            {
                "input" => await ((IInputGuardrail)made).CheckAsync(new InputGuardrailContext(Tenant, Run, "agent", [new ChatMessage(ChatRole.User, Fixture.AllowedText)], null), Ct),
                "toolCall" => await ((IToolCallGuardrail)made).CheckAsync(new ToolCallGuardrailContext(Tenant, Run, "agent", 1, "call-1",
                    new ToolDescriptor { Name = "lookup", Description = "Looks a thing up.", ParameterSchema = JsonElement.Parse("""{"type":"object"}"""), Risk = ToolRisk.ReadOnly },
                    JsonSerializer.SerializeToElement(new { query = Fixture.AllowedText }), null), Ct),
                _ => await ((IOutputGuardrail)made).CheckAsync(new OutputGuardrailContext(Tenant, Run, "agent", 1, Fixture.AllowedText, null, null), Ct),
            };
            Assert.True(verdict == GuardrailVerdict.Allowed, $"At the stage {stage}, the guardrail did not let an ordinary text through: {verdict}.");
        }
    }

    private object Make(string stage) =>
        Fixture.Factory.Create(Fixture.ValidSettings, new GuardrailActivation(new WorkspaceId("conformance"), Fixture.Services) { Id = $"{Fixture.Factory.Id}@tck", Run = RunId.New(TimeProvider.System), OutputSchema = Fixture.OutputSchema })
        ?? throw new InvalidOperationException($"The factory made nothing for the stage {stage}.");

    [GeneratedRegex("^[a-z][a-z0-9-]*(\\.[a-z0-9-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}
