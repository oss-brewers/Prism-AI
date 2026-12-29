using System.Text.Json;
using Prism.Studio.Canvas.References;

namespace Prism.Studio.Canvas.Tests.References;

public sealed class TemplateRendererTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static readonly Dictionary<string, JsonElement> _model = new(StringComparer.Ordinal)
    {
        ["sys"] = J.Of(new { query = "Where is my order?", conversation_turns = 3 }),
        ["kb"] = J.Of(new { results = new[] { new { title = "Alpha", score = 0.9 }, new { title = "Beta", score = 0.4 } }, empty = Array.Empty<string>() }),
        ["conv"] = J.Of(new { tier = "gold", note = (string?)null }),
    };

    // What a filter does has nothing to do with the two seconds a template has, which a busy machine can use up.
    private static readonly TemplateLimits _patient = new(Timeout: TimeSpan.FromMinutes(1));

    private static ValueTask<string> RenderAsync(string template, TemplateLimits? limits = null) => new TemplateRenderer(limits).RenderAsync(template, _model, Cancellation);

    [Fact]
    public async Task References__are_substituted()
    {
        (await RenderAsync("Q: {{ sys.query }} ({{ sys.conversation_turns }} turns) {{ kb.results[1].title }}")).Should().Be("Q: Where is my order? (3 turns) Beta");
    }

    [Fact]
    public async Task Conditionals_and_loops__work()
    {
        (await RenderAsync("{% if conv.tier == 'gold' %}VIP{% else %}standard{% endif %}")).Should().Be("VIP");
        (await RenderAsync("{% for r in kb.results %}{{ forloop.index }}.{{ r.title }} {% endfor %}")).Should().Be("1.Alpha 2.Beta ");
        (await RenderAsync("{% unless kb.empty.size > 0 %}none{% endunless %}{% if conv.note %}x{% endif %}")).Should().Be("none");
        (await RenderAsync("{% case conv.tier %}{% when 'gold' %}G{% else %}O{% endcase %}{{ kb.results | first | map: 'title' | upcase }}")).Should().Be("GALPHA");
    }

    [Theory]
    [InlineData("{% assign best = kb.results | first %}{{ best.title }}", "assign")]
    [InlineData("{% capture x %}y{% endcapture %}", "capture")]
    [InlineData("{% increment n %}", "increment")]
    [InlineData("{% cycle 'a', 'b' %}", "cycle")]
    [InlineData("{% tablerow r in kb.results %}{% endtablerow %}", "tablerow")]
    [InlineData("{% echo 'x' %}", "echo")]
    public async Task Only_if_unless_for_and_case__are_tags_a_template_may_use(string template, string tag)
    {
        // L03, section 2.5: nothing is assigned or captured, so a template is a function of its model.
        var act = async () => await RenderAsync(template);

        (await act.Should().ThrowAsync<TemplateException>()).Which.Message.Should().Contain($"'{tag}'");
        TemplateRenderer.Check(template).Should().ContainSingle().Which.Should().Contain(tag);
        TemplateRenderer.Check("{% raw %}{% assign x = 1 %}{% endraw %}{% comment %}c{% endcomment %}").Should().BeEmpty("raw text is text");
    }

    [Theory]
    [InlineData("{{ sys.query | upcase }}", "WHERE IS MY ORDER?")]
    [InlineData("{{ sys.query | truncate: 8 }}", "Where...")]
    [InlineData("{{ kb.results | map: 'title' | join: ', ' }}", "Alpha, Beta")]
    [InlineData("{{ conv.note | default: 'none' }}", "none")]
    [InlineData("{{ sys.conversation_turns | plus: 2 | times: 10 }}", "50")]
    [InlineData("{{ 'a,b,c' | split: ',' | size }}", "3")]
    [InlineData("{{ '<b>x</b>' | strip_html }}", "x")]
    [InlineData("{{ kb.results[0] | json }}", """{"title":"Alpha","score":0.9}""")]
    public async Task Allowed_filters__apply(string template, string expected)
    {
        (await RenderAsync(template)).Should().Be(expected);
    }

    [Theory]
    [InlineData("append: '!'", "a b", "a b!")]
    [InlineData("prepend: '!'", "a b", "!a b")]
    [InlineData("capitalize", "a b", "A b")]
    [InlineData("downcase", "A B", "a b")]
    [InlineData("upcase", "a b", "A B")]
    [InlineData("strip", " a ", "a")]
    [InlineData("lstrip", " a ", "a ")]
    [InlineData("rstrip", " a ", " a")]
    [InlineData("replace: 'a', 'o'", "a ba", "o bo")]
    [InlineData("replace_first: 'a', 'o'", "a ba", "o ba")]
    [InlineData("replace_last: 'a', 'o'", "a ba", "a bo")]
    [InlineData("remove: 'a'", "a ba", " b")]
    [InlineData("remove_first: 'a'", "a ba", " ba")]
    [InlineData("remove_last: 'a'", "a ba", "a b")]
    [InlineData("strip_html", "<i>a</i> b", "a b")]
    [InlineData("escape", "<a> & b", "&lt;a&gt; &amp; b")]
    [InlineData("escape_once", "&lt;a&gt; & b", "&lt;a&gt; &amp; b")]
    [InlineData("url_encode", "a b&c", "a+b%26c")]
    [InlineData("url_decode", "a+b%26c", "a b&c")]
    [InlineData("truncate: 5", "abcdefgh", "ab...")]
    [InlineData("truncatewords: 2", "a b c d", "a b...")]
    [InlineData("slice: 1, 2", "abcd", "bc")]
    [InlineData("size", "abcd", "4")]
    [InlineData("split: ' ' | first", "a b c", "a")]
    [InlineData("split: ' ' | last", "a b c", "c")]
    [InlineData("split: ' ' | join: '-'", "a b c", "a-b-c")]
    [InlineData("split: ' ' | reverse | join: '-'", "a b c", "c-b-a")]
    [InlineData("split: ' ' | sort | join: '-'", "b c a", "a-b-c")]
    [InlineData("split: ' ' | sort_natural | join: '-'", "b C a", "a-b-C")]
    [InlineData("split: ' ' | uniq | join: '-'", "a b a", "a-b")]
    [InlineData("split: ' ' | concat: kb.empty | size", "a b", "2")]
    [InlineData("plus: 2", "5", "7")]
    [InlineData("minus: 2", "5", "3")]
    [InlineData("times: 2", "5", "10")]
    [InlineData("divided_by: 2", "5", "2")]
    [InlineData("modulo: 3", "5", "2")]
    [InlineData("round", "5.5", "6")]
    [InlineData("ceil", "5.1", "6")]
    [InlineData("floor", "5.9", "5")]
    [InlineData("abs", "-5", "5")]
    [InlineData("at_least: 7", "5", "7")]
    [InlineData("at_most: 3", "5", "3")]
    [InlineData("date: '%Y'", "2026-12-16", "2026")]
    [InlineData("base64_encode", "a?>", "YT8+")]
    [InlineData("base64_decode", "YT8+", "a?>")]
    [InlineData("base64_url_safe_encode", "a?>", "YT8-")]
    [InlineData("base64_url_safe_decode", "YT8-", "a?>")]
    public async Task Each_filter_of_the_allow_list__does_what_its_name_says(string filter, string value, string expected)
    {
        var model = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["x"] = J.Of(new { v = value }), ["kb"] = _model["kb"] };

        var rendered = await new TemplateRenderer(_patient).RenderAsync($"{{{{ x.v | {filter} }}}}", model, Cancellation);

        rendered.Should().Be(expected);
        TemplateRenderer.Check($"{{{{ x.v | {filter} }}}}").Should().BeEmpty();
    }

    [Fact]
    public async Task Filters_of_lists_and_lines__do_what_their_names_say()
    {
        var model = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["x"] = J.Of(new { lines = "a\nb", rows = new object?[] { new { n = 1, ok = true }, new { n = 2, ok = false }, null } }),
        };
        async Task<string> Render(string template) => await new TemplateRenderer(_patient).RenderAsync(template, model, Cancellation);

        (await Render("{{ x.lines | strip_newlines }}")).Should().Be("ab");
        (await Render("{{ x.lines | newline_to_br }}")).Should().Contain("<br").And.Contain("a").And.Contain("b");
        (await Render("{{ x.rows | compact | size }} of {{ x.rows | size }}")).Should().Be("2 of 3");
        (await Render("{{ x.rows | compact | where: 'ok', true | map: 'n' | join: ',' }}")).Should().Be("1");
        (await Render("{{ x.rows | compact | sum: 'n' }}")).Should().Be("3");
        (await Render("{% if x.rows[0].ok %}yes{% endif %}{% if x.rows[1].ok %}no{% endif %}")).Should().Be("yes", "a truth value stays one");
    }

    [Fact]
    public async Task A_refusal__says_what_was_refused_and_which_limit()
    {
        async Task<string> Refused(string template, TemplateLimits? limits = null) =>
            (await FluentActions.Awaiting(async () => await RenderAsync(template, limits)).Should().ThrowAsync<TemplateException>()).Which.Message;

        (await Refused("{% include 'x' %}")).Should().Be("The tag 'include' is not allowed in a template.");
        (await Refused("{% for %}")).Should().StartWith("The template's syntax is wrong: ").And.HaveLength("The template's syntax is wrong: ".Length + TemplateRenderer.Check("{% for %}").Single().Length);
        (await Refused("{{ sys.query | shell }}")).Should().StartWith("The template uses a filter that is not allowed: ").And.Contain("shell");
        (await Refused("{% for i in (1..1000) %}xxxxxxxxxx{% endfor %}", new TemplateLimits(MaximumOutputCharacters: 500))).Should().Be("The template rendered more than 500 characters.");
        (await Refused("{% for i in (1..50000) %}{% endfor %}", new TemplateLimits(MaximumSteps: 1_000))).Should().Be("The template took more than 1000 steps.");
        (await Refused($"{{% for i in (1..{TemplateRenderer.MaximumCollectionSize + 1}) %}}{{% endfor %}}")).Should().Be($"The template made a list of more than {TemplateRenderer.MaximumCollectionSize} items.");
        new TemplateException().Message.Should().Be("The template cannot be rendered.");
        new TemplateLimits().EffectiveTimeout.Should().Be(TemplateLimits.DefaultTimeout);
        new TemplateLimits(Timeout: TimeSpan.FromSeconds(9)).EffectiveTimeout.Should().Be(TimeSpan.FromSeconds(9));
    }

    [Fact]
    public async Task A_filter_not_on_the_allow_list__is_refused()
    {
        TemplateFilters.Allowed.Should().Contain(["upcase", "join", "default"]).And.NotContain("shell");

        var act = async () => await RenderAsync("{{ sys.query | shell }}");

        (await act.Should().ThrowAsync<TemplateException>()).Which.Code.Should().Be(TemplateException.DisallowedCode);
        TemplateRenderer.Check("{{ sys.query | shell }} | {{ x | upcase }}").Should().ContainSingle().Which.Should().Contain("shell");
        TemplateRenderer.Check("a | b | {{ x | upcase }}").Should().BeEmpty("a pipe in plain text is not a filter");
    }

    [Theory]
    [InlineData("{% include 'secrets' %}", "include")]
    [InlineData("{%- render 'other' -%}", "render")]
    [InlineData("{% layout 'x' %}", "layout")]
    public async Task A_tag_that_reads_files__is_refused(string template, string tag)
    {
        var act = async () => await RenderAsync(template);

        (await act.Should().ThrowAsync<TemplateException>()).Which.Code.Should().Be(TemplateException.DisallowedCode);
        TemplateRenderer.Check(template).Should().ContainSingle().Which.Should().Contain(tag);
    }

    [Fact]
    public async Task A_file_tag_inside_a_liquid_block__or_a_function_call__does_not_parse()
    {
        TemplateRenderer.Check("{% liquid\ninclude 'secrets'\n%}").Should().ContainSingle("liquid is not a tag a template may use");
        TemplateRenderer.Check("{{ sys.query(1) }}").Should().ContainSingle("functions are not allowed");
        var act = async () => await RenderAsync("{% liquid\nrender 'other'\n%}");

        (await act.Should().ThrowAsync<TemplateException>()).Which.Code.Should().Be(TemplateException.DisallowedCode);
    }

    [Fact]
    public async Task A_template_that_does_not_parse__is_reported()
    {
        TemplateRenderer.Check("{% if x %}no end").Should().ContainSingle();
        TemplateRenderer.Check("{% if conv.tier == 'gold' %}ok{% endif %}").Should().BeEmpty();
        var act = async () => await RenderAsync("{% for %}");

        (await act.Should().ThrowAsync<TemplateException>()).Which.Code.Should().Be(TemplateException.SyntaxCode);
    }

    [Fact]
    public async Task Output_beyond_the_cap__fails()
    {
        var act = async () => await RenderAsync("{% for i in (1..1000) %}xxxxxxxxxx{% endfor %}", new TemplateLimits(MaximumOutputCharacters: 500));

        (await act.Should().ThrowAsync<TemplateException>()).Which.Code.Should().Be(TemplateException.OutputLimitCode);
        (await RenderAsync("{% for i in (1..40) %}xxxxxxxxxx{% endfor %}", new TemplateLimits(MaximumOutputCharacters: 500))).Should().HaveLength(400);
    }

    [Fact]
    public async Task A_template_that_runs_too_long__fails()
    {
        var steps = async () => await RenderAsync("{% for i in (1..50000) %}{% endfor %}", new TemplateLimits(MaximumSteps: 1_000));
        var time = async () => await RenderAsync("{% for i in (1..1000) %}{% for j in (1..1000) %}{% for k in (1..1000) %}{% endfor %}{% endfor %}{% endfor %}", new TemplateLimits(MaximumSteps: 0, Timeout: TimeSpan.FromMilliseconds(50)));

        (await steps.Should().ThrowAsync<TemplateException>()).Which.Code.Should().Be(TemplateException.TimeLimitCode);
        (await time.Should().ThrowAsync<TemplateException>()).Which.Code.Should().Be(TemplateException.TimeLimitCode);
    }

    [Fact]
    public async Task A_template_in_a_variable_value__is_inert()
    {
        var model = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["user"] = J.Of(new { text = "{{ env.SECRET }} {% include 'x' %}" }),
            ["env"] = J.Of(new { SECRET = "s3cret" }),
        };

        var rendered = await new TemplateRenderer().RenderAsync("You said: {{ user.text }}", model, Cancellation);

        rendered.Should().Be("You said: {{ env.SECRET }} {% include 'x' %}").And.NotContain("s3cret");
    }

    [Fact]
    public async Task The_model_is_plain_data__with_no_host_object_to_reach()
    {
        (await RenderAsync("[{{ sys.query.GetType }}][{{ sys.Length }}][{{ kb.results.Count }}]")).Should().Be("[][][]");
        (await RenderAsync("{{ kb.results.size }} {{ sys.query.size }}")).Should().Be("2 18");
    }
}

public sealed class RuleEvaluatorComparisonTests
{
    private static bool Eval(string left, string op, string? right = null) =>
        RuleEvaluator.Compare(J.Parse(left), op, right is null ? default : J.Parse(right));

    [Theory]
    [InlineData("\"gold\"", "\"gold\"", true)]
    [InlineData("\"gold\"", "\"Gold\"", false)]
    [InlineData("3", "3.0", true)]
    [InlineData("3", "\"3\"", true)]
    [InlineData("\"3\"", "\"3.0\"", false)]
    [InlineData("true", "\"true\"", true)]
    [InlineData("false", "\"TRUE\"", false)]
    [InlineData("null", "null", true)]
    [InlineData("null", "\"\"", false)]
    [InlineData("[1,2]", "[1,2]", true)]
    [InlineData("{\"a\":1}", "{\"a\":1}", true)]
    [InlineData("[1,2]", "\"[1,2]\"", false)]
    [InlineData("1", "true", false)]
    public void Equals_and_not_equal__follow_the_coercion_rules(string left, string right, bool equal)
    {
        Eval(left, "equals", right).Should().Be(equal);
        Eval(left, "not_equals", right).Should().Be(!equal);
    }

    [Theory]
    [InlineData("5", "3", 1)]
    [InlineData("3", "3", 0)]
    [InlineData("2", "3", -1)]
    [InlineData("\"10\"", "9", 1)]
    [InlineData("\"10\"", "\"9\"", 1)]
    [InlineData("\"apple\"", "\"banana\"", -1)]
    [InlineData("-1.5", "-1.25", -1)]
    public void Ordering__compares_numbers_as_numbers__and_text_ordinally(string left, string right, int order)
    {
        Eval(left, "gt", right).Should().Be(order > 0);
        Eval(left, "gte", right).Should().Be(order >= 0);
        Eval(left, "lt", right).Should().Be(order < 0);
        Eval(left, "lte", right).Should().Be(order <= 0);
    }

    [Theory]
    [InlineData("\"abc\"", "5")]
    [InlineData("true", "false")]
    [InlineData("null", "1")]
    [InlineData("[1]", "[2]")]
    public void Values_that_cannot_be_ordered__fail_every_ordering(string left, string right)
    {
        foreach (var op in new[] { "gt", "gte", "lt", "lte" })
        {
            Eval(left, op, right).Should().BeFalse($"{left} {op} {right}");
        }
    }

    [Theory]
    [InlineData("\"refund please\"", "\"refund\"", true)]
    [InlineData("\"refund please\"", "\"Refund\"", false)]
    [InlineData("\"order 42\"", "42", true)]
    [InlineData("[\"a\",\"b\"]", "\"b\"", true)]
    [InlineData("[1,2,3]", "\"2\"", true)]
    [InlineData("[\"a\"]", "\"b\"", false)]
    [InlineData("[1,2,3]", "2", true)]
    [InlineData("{\"vip\":true}", "\"vip\"", true)]
    [InlineData("{\"vip\":true}", "\"other\"", false)]
    [InlineData("42", "4", false)]
    [InlineData("null", "\"x\"", false)]
    public void Contains_and_not_contains__look_into_text__arrays_and_objects(string left, string right, bool contains)
    {
        Eval(left, "contains", right).Should().Be(contains);
        Eval(left, "not_contains", right).Should().Be(!contains);
    }

    [Theory]
    [InlineData("\"hello world\"", "\"hello\"", true, false)]
    [InlineData("\"hello world\"", "\"world\"", false, true)]
    [InlineData("[1,2,3]", "1", true, false)]
    [InlineData("[1,2,3]", "3", false, true)]
    [InlineData("[]", "1", false, false)]
    [InlineData("12", "1", false, false)]
    [InlineData("\"v2\"", "2", false, true)]
    public void Starts_and_ends_with__look_at_the_edges_of_text_and_arrays(string left, string right, bool starts, bool ends)
    {
        Eval(left, "starts_with", right).Should().Be(starts);
        Eval(left, "ends_with", right).Should().Be(ends);
    }

    [Theory]
    [InlineData("null", true)]
    [InlineData("\"\"", true)]
    [InlineData("[]", true)]
    [InlineData("{}", true)]
    [InlineData("\" \"", false)]
    [InlineData("0", false)]
    [InlineData("false", false)]
    [InlineData("[null]", false)]
    public void Empty_and_not_empty__mean_null_or_nothing_in_it(string value, bool empty)
    {
        Eval(value, "is_empty").Should().Be(empty);
        Eval(value, "is_not_empty").Should().Be(!empty);
        RuleComparisons.IsEmpty(default).Should().BeTrue("a value that does not exist is empty");
    }

    [Fact]
    public void Groups__combine_with_all_and_any__and_nest()
    {
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["{{sys.query}}"] = J.Of("I want a refund"),
            ["{{conv.tier}}"] = J.Of("gold"),
            ["{{sys.conversation_turns}}"] = J.Of(1),
        };
        var resolved = new List<string>();
        JsonElement Resolve(JsonElement value)
        {
            var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
            resolved.Add(text);
            return values.TryGetValue(text, out var found) ? found : value;
        }

        var group = new RuleGroup(true,
        [
            new RuleLeaf(J.Of("{{sys.query}}"), "contains", J.Of("refund")),
            new RuleGroup(false,
            [
                new RuleLeaf(J.Of("{{conv.tier}}"), "equals", J.Of("silver")),
                new RuleLeaf(J.Of("{{sys.conversation_turns}}"), "lt", J.Of(2)),
            ]),
        ]);

        RuleEvaluator.Evaluate(group, Resolve).Should().BeTrue();
        RuleEvaluator.Evaluate(new RuleGroup(true, [new RuleLeaf(J.Of("{{conv.tier}}"), "equals", J.Of("silver")), new RuleLeaf(J.Of("{{sys.query}}"), "is_not_empty", null)]), Resolve).Should().BeFalse();
        RuleEvaluator.Evaluate(new RuleGroup(false, []), Resolve).Should().BeFalse("no rule holds in an empty any");
        RuleEvaluator.Evaluate(new RuleGroup(true, []), Resolve).Should().BeTrue("every rule holds in an empty all");
        resolved.Clear();
        RuleEvaluator.Evaluate(new RuleGroup(false, [new RuleLeaf(J.Of("{{conv.tier}}"), "equals", J.Of("gold")), new RuleLeaf(J.Of("{{never}}"), "is_empty", null)]), Resolve).Should().BeTrue();
        resolved.Should().NotContain("{{never}}", "an any stops at the first rule that holds");
    }

    [Fact]
    public void A_rule__reads_from_JSON()
    {
        const string Json = """
            {"any":[
              {"left":"{{sys.query}}","operator":"starts_with","right":"refund","ignoreCase":true},
              {"left":"{{kb.results}}","operator":"is_empty"}]}
            """;

        var rule = RuleChecker.Read(JsonElement.Parse(Json))!;

        var group = rule.Should().BeOfType<RuleGroup>().Which;
        group.All.Should().BeFalse();
        group.Rules.Should().HaveCount(2);
        ((RuleLeaf)group.Rules[0]).Operator.Should().Be("starts_with");
        ((RuleLeaf)group.Rules[0]).IgnoreCase.Should().BeTrue();
        ((RuleLeaf)group.Rules[1]).Right.Should().BeNull();
    }

    [Fact]
    public void An_operator_outside_the_list__is_refused()
    {
        var act = () => RuleEvaluator.Compare(J.Of(1), "about", J.Of(1));

        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
