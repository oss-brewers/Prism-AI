using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Storage;
using Prism.Agents.Tools;
using Prism.Agents.Tools.Pipeline;
using StoredVerdict = Prism.Agents.Storage.ToolVerdict;
using ToolVerdict = Prism.Agents.Tools.Pipeline.ToolVerdict;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.2: argument validation (design 06, sections 3 and 4.1; TOOL-2). Missing, extra and wrongly typed arguments are
/// <c>Invalid</c>, each with a message the model can act on; a valid call passes unchanged; and a call that is not valid is recorded as a denial,
/// so the tool is never invoked with it.</summary>
[Trait("Category", "Unit")]
public sealed class ToolArgumentValidationTests
{
    private static readonly JsonElement Schema = JsonElement.Parse("""
        {"type":"object","properties":{
          "number":{"type":"string","minLength":3},
          "amount":{"type":"number","minimum":0,"exclusiveMaximum":1000},
          "count":{"type":"integer"},
          "reason":{"enum":["damaged","late"]},
          "tags":{"type":"array","items":{"type":"string"},"maxItems":2},
          "address":{"type":"object","properties":{"city":{"type":"string"}},"required":["city"],"additionalProperties":false},
          "order_code":{"type":"string","pattern":"^ORD-[0-9]+$"}
        },"required":["number","amount"]}
        """);

    [Fact]
    public void A_missing_argument_is_invalid()
    {
        JsonSchemaChecker.Check(Schema, Args("""{"number":"ORD-1"}""")).Should().Equal("'/amount' is required.");
    }

    [Fact]
    public void An_extra_argument_is_invalid()
    {
        JsonSchemaChecker.Check(Schema, Args("""{"number":"ORD-1","amount":5,"refund_all":true}""")).Should().Equal("'/refund_all' is not an argument of the tool.");
        JsonSchemaChecker.Check(Schema, Args("""{"number":"ORD-1","amount":5,"address":{"city":"Oslo","zip":"0150"}}""")).Should().Equal("'/address/zip' is not allowed.");
        JsonSchemaChecker.Check(JsonElement.Parse("""{"type":"object"}"""), Args("""{"anything":1}""")).Should().BeEmpty("a schema that lists no property takes any argument");
        JsonSchemaChecker.Check(JsonElement.Parse("""{"type":"object","properties":{},"additionalProperties":true}"""), Args("""{"anything":1}""")).Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{"number":42,"amount":5}""", "'/number' must be string.")]
    [InlineData("""{"number":"ORD-1","amount":"five"}""", "'/amount' must be number.")]
    [InlineData("""{"number":"ORD-1","amount":5,"count":1.5}""", "'/count' must be integer.")]
    [InlineData("""{"number":"O1","amount":5}""", "'/number' must have at least 3 characters.")]
    [InlineData("""{"number":"ORD-1","amount":-1}""", "'/amount' must be at least 0.")]
    [InlineData("""{"number":"ORD-1","amount":1000}""", "'/amount' must be less than 1000.")]
    [InlineData("""{"number":"ORD-1","amount":5,"reason":"bored"}""", "'/reason' must be one of \"damaged\", \"late\".")]
    [InlineData("""{"number":"ORD-1","amount":5,"tags":["a",2]}""", "'/tags/1' must be string.")]
    [InlineData("""{"number":"ORD-1","amount":5,"tags":["a","b","c"]}""", "'/tags' must have at most 2 items.")]
    [InlineData("""{"number":"ORD-1","amount":5,"address":{}}""", "'/address/city' is required.")]
    [InlineData("""[1]""", "The arguments must be object.")]
    public void A_wrongly_typed_argument_is_invalid_with_a_message_the_model_can_act_on(string arguments, string message)
    {
        JsonSchemaChecker.Check(Schema, Args(arguments)).Should().Equal(message);
    }

    [Theory]
    [InlineData("""{"const":"v1"}""", "\"v2\"", "The arguments must be \"v1\".")]
    [InlineData("""{"type":"string","maxLength":2}""", "\"abc\"", "The arguments must have at most 2 characters.")]
    [InlineData("""{"type":"array","minItems":2}""", "[1]", "The arguments must have at least 2 items.")]
    [InlineData("""{"type":"number","exclusiveMinimum":0}""", "0", "The arguments must be more than 0.")]
    [InlineData("""{"type":"number","maximum":5}""", "6", "The arguments must be at most 5.")]
    [InlineData("""{"type":["string","null"]}""", "1", "The arguments must be string or null.")]
    [InlineData("""{"type":"boolean"}""", "\"yes\"", "The arguments must be boolean.")]
    [InlineData("""false""", "1", "The arguments is not allowed.")]
    public void Each_keyword_of_the_subset_is_checked(string schema, string value, string message)
    {
        JsonSchemaChecker.Check(JsonElement.Parse(schema), JsonElement.Parse(value)).Should().Equal(message);
    }

    [Theory]
    [InlineData("""{"type":["string","null"]}""", "null")]
    [InlineData("""{"type":{"weird":true}}""", "1")]
    [InlineData("""{"type":"integer"}""", "4.0")]
    [InlineData("""{"x-unknown":1}""", "{}")]
    [InlineData("""true""", "{}")]
    [InlineData("""{"type":"object","additionalProperties":{"type":"string"}}""", """{"a":"b"}""")]
    public void A_value_that_meets_the_schema_has_no_fault(string schema, string value)
    {
        JsonSchemaChecker.Check(JsonElement.Parse(schema), JsonElement.Parse(value)).Should().BeEmpty();
    }

    // The integration pass of 2026-12-24 (third): pattern was ignored, so a string the schema's regular expression refuses passed. It is
    // ECMA-262's pattern, matched anywhere in the string unless anchored, with \d ASCII as ECMA-262 has it.
    [Theory]
    [InlineData("^ORD-\\d+$", "\"ORD-12\"", null)]
    [InlineData("^ORD-\\d+$", "\"ORD-12a\"", "The arguments must match the pattern /^ORD-\\d+$/.")]
    [InlineData("\\d", "\"abc4\"", null)]
    [InlineData("^\\d+$", "\"\u0663\u0664\"", "The arguments must match the pattern /^\\d+$/.")]
    [InlineData("^\\p{L}+$", "\"Zo\u00EB\"", null)]
    [InlineData("^[a-z]+$", "\"Zoe\"", "The arguments must match the pattern /^[a-z]+$/.")]
    [InlineData("(unclosed", "\"x\"", "The arguments cannot be checked: the schema's pattern /(unclosed/ is not a regular expression.")]
    public void A_string_is_checked_against_the_schemas_pattern(string pattern, string value, string? fault)
    {
        var schema = JsonElement.Parse($$"""{"type":"string","pattern":{{JsonSerializer.Serialize(pattern)}}}""");

        var faults = JsonSchemaChecker.Check(schema, JsonElement.Parse(value));

        if (fault is null)
        {
            faults.Should().BeEmpty();
        }
        else
        {
            faults.Should().Equal(fault);
        }
    }

    [Fact]
    public void A_pattern_that_backtracks_without_end_fails_the_value_within_its_time_limit()
    {
        var schema = JsonElement.Parse("""{"type":"string","pattern":"^(a+)+$"}""");
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var faults = JsonSchemaChecker.Check(schema, JsonElement.Parse($"\"{new string('a', 40)}!\""));

        faults.Should().Equal("The arguments could not be checked against the pattern /^(a+)+$/ in time.");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30), "the match stops at its time limit, far below the test's patience");
        JsonSchemaChecker.Check(JsonElement.Parse("""{"pattern":"^x"}"""), JsonElement.Parse("12")).Should().BeEmpty("pattern applies to strings alone");
    }

    [Fact]
    public async Task A_call_whose_argument_breaks_its_pattern_is_invalid_and_the_tool_is_not_invoked()
    {
        var arguments = Args("""{"number":"ORD-1","amount":5,"order_code":"1-ORD"}""");

        var (verdict, _) = await Screener().ScreenAsync(Call(arguments), TestContext.Current.CancellationToken);

        verdict.Should().BeOfType<ToolVerdict.Invalid>().Which.Errors.Should().Equal("'/order_code' must match the pattern /^ORD-[0-9]+$/.");
        (await Screener().ScreenAsync(Call(Args("""{"number":"ORD-1","amount":5,"order_code":"ORD-77"}""")), TestContext.Current.CancellationToken)).Verdict
            .Should().Be(ToolVerdict.Allow.Unchanged);
    }

    [Fact]
    public async Task A_valid_call_passes_unchanged()
    {
        var arguments = Args("""{"number":"ORD-1","amount":5,"tags":["x"],"address":{"city":"Oslo"}}""");

        var (verdict, effective) = await Screener().ScreenAsync(Call(arguments), TestContext.Current.CancellationToken);

        verdict.Should().Be(ToolVerdict.Allow.Unchanged);
        JsonElement.DeepEquals(effective, arguments).Should().BeTrue();
    }

    [Fact]
    public async Task The_tool_is_never_invoked_with_invalid_arguments()
    {
        var arguments = Args("""{"number":42}""");

        var (verdict, effective) = await Screener().ScreenAsync(Call(arguments), TestContext.Current.CancellationToken);
        var record = ScreeningJournal.Record(Run, 0, new FunctionCallContent("c1", "refund"), 0, Binding, arguments, effective, verdict);

        verdict.Should().BeOfType<ToolVerdict.Invalid>().Which.Errors.Should().Equal("'/amount' is required.", "'/number' must be string.");
        (record.Verdict, record.VerdictReason).Should().Be((StoredVerdict.Deny,
            "tool.arguments_invalid: The arguments are not valid for the tool 'refund':\n- '/amount' is required.\n- '/number' must be string."));
        DenialResult.CodeOf(record.VerdictReason).Should().Be(AgentErrorCodes.ToolArgumentsInvalid);
    }

    [Fact]
    public void The_verdicts_map_to_the_journals_three()
    {
        var arguments = Args("""{"number":"ORD-1","amount":5}""");
        var changed = Args("""{"number":"ORD-1","amount":1}""");
        var call = new FunctionCallContent("c1", "refund");

        ScreeningJournal.Record(Run, 3, call, 0, Binding, arguments, changed, new ToolVerdict.Allow(changed)).Should().Match<ToolCallRecord>(r =>
            r.Verdict == StoredVerdict.Allow && r.EffectiveArguments!.Value.GetProperty("amount").GetInt32() == 1 && r.Risk == ToolRisk.Destructive);
        ScreeningJournal.Record(Run, 3, call, 0, Binding, arguments, arguments, ToolVerdict.Allow.Unchanged).EffectiveArguments.Should().BeNull();
        var approval = ScreeningJournal.Record(Run, 3, call, 0, Binding, arguments, arguments, new ToolVerdict.NeedsApproval(new ApprovalNeed(["user:ana"], null, "Ana decides.")));
        (approval.Verdict, approval.VerdictReason, approval.ApprovalRef).Should().Be((StoredVerdict.Approval, "Ana decides.", $"{Run}/3/c1"));
        ScreeningJournal.Record(Run, 3, new FunctionCallContent("c2", "nope"), 1, null, arguments, arguments, DenialResult.Unknown("nope"))
            .Should().Match<ToolCallRecord>(r => r.Risk == ToolRisk.Destructive && r.Verdict == StoredVerdict.Deny && r.Ordinal == 1);
        DenialResult.CodeOf("no code here").Should().BeNull();
        DenialResult.CodeOf("made.up: a code that is not in the catalogue").Should().BeNull();
    }

    private static readonly RunId Run = RunId.Parse("01942f1e-2c4b-7d1a-9b3e-5f6a7b8c9d0e");

    private static readonly ToolBinding Binding = new(Definition.Agents.WithSchema("refund", Schema.GetRawText()),
        new ToolDescriptor { Name = "refund", Description = "Refunds.", ParameterSchema = Schema, Risk = ToolRisk.Destructive });

    private static JsonElement Args(string json) => JsonElement.Parse(json);

    private static ToolCallScreener Screener() =>
        new([ToolAllowList.Instance, ToolArgumentValidation.Instance], TimeSpan.FromSeconds(10), new FakeTimeProvider(), NullLogger.Instance);

    private static ToolScreeningCall Call(JsonElement arguments) => new()
    {
        Run = new RunRecord
        {
            Tenant = new Tenancy.TenantId("acme"),
            Id = Run,
            RootRun = Run,
            Session = SessionId.Parse("01942f1e-2c4b-7d1a-9b3e-5f6a7b8c9d0f"),
            AgentName = "support",
            AgentVersion = "1",
            ConfigHash = "hash",
            Limits = RunLimits.Default,
            StatusAt = DateTimeOffset.UnixEpoch,
            CreatedAt = DateTimeOffset.UnixEpoch,
        },
        Agent = Definition.Agents.Support().AddTool(Binding.Function, ToolRisk.Destructive).Build(),
        Step = 0,
        CallId = "c1",
        Tool = "refund",
        Binding = Binding,
        ModelArguments = arguments,
        Arguments = arguments,
        Services = EmptyServices.Instance,
    };

    private sealed class EmptyServices : IServiceProvider
    {
        public static EmptyServices Instance { get; } = new();

        public object? GetService(Type serviceType) => null;
    }
}
