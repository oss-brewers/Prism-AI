using System.Text.Json;
using Prism.Studio.Canvas.References;

namespace Prism.Studio.Canvas.Tests.References;

/// <summary>The template sandbox (T5.4; L03, section 2.5): no forbidden tag renders, the limits hold, and a secret is never in a model.</summary>
public sealed class TemplateSandboxTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("{% include 'x' %}")]
    [InlineData("{% render 'x' %}")]
    [InlineData("{% assign a = 1 %}")]
    [InlineData("{% capture a %}b{% endcapture %}")]
    [InlineData("{% layout 'x' %}")]
    [InlineData("{% liquid echo 1 %}")]
    [InlineData("{% decrement n %}")]
    [InlineData("{%- assign a = 1 -%}")]
    public async Task No_forbidden_tag_renders(string template)
    {
        var act = async () => await new TemplateRenderer().RenderAsync(template, new TemplateModel(), Ct);

        (await act.Should().ThrowAsync<TemplateException>()).Which.Code.Should().Be(TemplateException.DisallowedCode);
    }

    [Fact]
    public async Task The_allowed_tags_render()
    {
        var model = new TemplateModel().With("conv", JsonElement.Parse("""{"tier":"gold","items":[1,2,3]}"""));

        var text = await new TemplateRenderer().RenderAsync(
            "{% if conv.tier == 'gold' %}G{% endif %}{% unless conv.tier == 'x' %}U{% endunless %}{% for i in conv.items %}{% if i == 3 %}{% break %}{% endif %}{{ i }}{% endfor %}{% case conv.tier %}{% when 'gold' %}C{% endcase %}{% raw %}{{ raw }}{% endraw %}{% comment %}no{% endcomment %}",
            model, Ct);

        text.Should().Be("GU12C{{ raw }}");
    }

    [Fact]
    public async Task The_limits_hold_ten_thousand_steps_and_256_KB()
    {
        new TemplateLimits().MaximumSteps.Should().Be(10_000);
        new TemplateLimits().MaximumOutputCharacters.Should().Be(256 * 1024);
        var renderer = new TemplateRenderer(new TemplateLimits(Timeout: TimeSpan.FromMinutes(1)));

        var steps = async () => await renderer.RenderAsync("{% for i in (1..20000) %}{% endfor %}", new TemplateModel(), Ct);
        var roomy = new TemplateRenderer(new TemplateLimits(MaximumSteps: 100_000, Timeout: TimeSpan.FromMinutes(1)));
        var output = async () => await roomy.RenderAsync("{% for i in (1..9000) %}" + new string('x', 40) + "{% endfor %}", new TemplateModel(), Ct);

        (await steps.Should().ThrowAsync<TemplateException>()).Which.Code.Should().Be(TemplateException.TimeLimitCode);
        (await output.Should().ThrowAsync<TemplateException>()).Which.Code.Should().Be(TemplateException.OutputLimitCode);
        (await renderer.RenderAsync("{% for i in (1..100) %}x{% endfor %}", new TemplateModel(), Ct)).Should().HaveLength(100);
    }

    [Fact]
    public async Task A_secret_environment_entry_is_never_given_to_a_template()
    {
        CanvasEnvironmentVariable[] entries =
        [
            new("apiKey", Secret: true) { Credential = "orders-api" },
            new("region") { Value = "eu-west" },
            new("tier"),
        ];
        var model = new TemplateModel().WithEnvironment(entries, new Dictionary<string, string> { ["apiKey"] = "s3cret", ["tier"] = "gold" });

        var text = await new TemplateRenderer().RenderAsync("[{{ env.apiKey }}][{{ env.region }}][{{ env.tier }}]", model, Ct);

        text.Should().Be("[][eu-west][gold]");
        model.Roots["env"].TryGetProperty("apiKey", out _).Should().BeFalse();
        var direct = () => new TemplateModel().With("env", JsonElement.Parse("""{"apiKey":"s3cret"}"""));
        direct.Should().Throw<ArgumentException>("the environment is set only from the document's entries");
    }

    [Fact]
    public void The_scopes_are_reserved_and_sys_has_its_keys()
    {
        VariableRoots.All.Should().BeEquivalentTo(["sys", "conv", "env", "loop", "item"]);
        VariableRoots.SystemKeys.Keys.Should().Contain(["query", "user_id", "conversation_turns", "files", "history", "run_id", "session_id", "app", "started_at"]);
    }
}

/// <summary>The grammar of L03, section 2.1, as the moved parser now holds it.</summary>
public sealed class ReferenceGrammarTests
{
    [Theory]
    [InlineData("{{ a.text | upcase }}", 0)]
    [InlineData("{{ a.text | shout }}", 1)]
    [InlineData("{{ a.my-key }}", 1)]
    [InlineData("{{ a.my_key }}", 0)]
    [InlineData("{{ my-node.text }}", 0)]
    [InlineData("{{ a[\"any key\"] }}", 0)]
    [InlineData("{{ _private.x }}", 1)]
    [InlineData("{{ a.text | truncate: 10 | default: 'x' }}", 0)]
    public void Names_roots_and_filters_follow_the_grammar(string text, int errors)
    {
        ReferenceParser.Parse(text).Errors.Should().HaveCount(errors);
    }

    [Fact]
    public void A_whole_reference_keeps_its_type_and_a_filter_makes_a_template()
    {
        ReferenceParser.Parse("{{ a.items }}").Whole!.Text.Should().Be("a.items");
        ReferenceParser.Parse("{{ a.items | first }}").Whole.Should().BeNull();
        ReferenceParser.Parse("x {{ a.items }}").IsTemplate.Should().BeTrue();
        ReferenceParser.Parse("plain").Should().BeSameAs(ParsedText.Plain);
    }
}
