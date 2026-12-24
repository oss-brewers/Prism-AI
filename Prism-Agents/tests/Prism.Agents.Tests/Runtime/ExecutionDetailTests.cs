using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tests.Hooks;
using Prism.Agents.Tools;
using Prism.Gateway;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.11: the parts of structured output, inputs, parallel calls and the dry run that decide alone (design 04, section 9): how the
/// output contract is asked for and checked, how a repair is worded and counted, what a dry run tells the model and returns, when several calls
/// are asked for, and how a part of the input is refused.</summary>
[Trait("Category", "Unit")]
public sealed class ExecutionDetailTests
{
    private static readonly JsonElement Schema = JsonElement.Parse("""{"type":"object","properties":{"order":{"type":"string"}},"required":["order"]}""");
    private static readonly ModelDescriptor Capable = Model("scripted/capable", ModelCapabilities.Tools | ModelCapabilities.StructuredOutput | ModelCapabilities.ParallelToolCalls);
    private static readonly ModelDescriptor Plain = Model("scripted/plain", ModelCapabilities.Tools);

    [Fact]
    public void A_native_contract_asks_with_the_schema_where_every_model_of_the_route_declares_structured_output()
    {
        var options = new ChatOptions { Instructions = "Help." };
        var logger = new CapturingLogger();

        OutputContract.Apply(options, Agent(OutputMode.Native), [Capable], logger);

        var format = options.ResponseFormat.Should().BeOfType<ChatResponseFormatJson>().Which;
        (format.SchemaName, options.Instructions).Should().Be(("resolution", "Help."));
        logger.Messages.Should().BeEmpty();
    }

    [Fact]
    public void A_native_contract_falls_to_the_instructions_where_a_model_of_the_route_does_not_declare_it_and_says_so()
    {
        var options = new ChatOptions { Instructions = "Help." };
        var logger = new CapturingLogger();

        OutputContract.Apply(options, Agent(OutputMode.Native), [Capable, Plain], logger);

        options.ResponseFormat.Should().BeNull();
        options.Instructions.Should().Be("Help.\n\n" + OutputContract.Instruction(Agent(OutputMode.Native).Output!));
        logger.Messages.Should().ContainSingle().Which.Should().Contain("scripted/plain").And.Contain("resolution");
    }

    [Fact]
    public void A_validated_contract_is_asked_in_the_instructions_alone_and_says_nothing_of_a_fall()
    {
        var options = new ChatOptions();
        var logger = new CapturingLogger();

        OutputContract.Apply(options, Agent(OutputMode.Validated), [Plain], logger);

        (options.ResponseFormat, options.Instructions).Should().Be(((ChatResponseFormat?)null, OutputContract.Instruction(Agent(OutputMode.Validated).Output!)));
        logger.Messages.Should().BeEmpty();
        OutputContract.Instruction(Agent(OutputMode.Validated).Output!).Should().Contain("'resolution'").And.Contain(Schema.GetRawText());
    }

    [Fact]
    public void An_agent_without_a_contract_changes_nothing()
    {
        var options = new ChatOptions { Instructions = "Help." };

        OutputContract.Apply(options, Agent(null), [Plain], new CapturingLogger());

        (options.ResponseFormat, options.Instructions).Should().Be(((ChatResponseFormat?)null, "Help."));
    }

    [Theory]
    [InlineData("""{"order":"42"}""")]
    [InlineData("  {\"order\":\"42\"}  ")]
    [InlineData("```json\n{\"order\":\"42\"}\n```")]
    [InlineData("```\n{\"order\":\"42\"}")]
    public void A_valid_answer_is_parsed_with_or_without_a_fence(string text)
    {
        var (value, errors) = OutputContract.Check(Agent(OutputMode.Validated).Output!, text);

        errors.Should().BeEmpty();
        value!.Value.GetProperty("order").GetString().Should().Be("42");
    }

    [Theory]
    [InlineData(null, "The answer is empty; one JSON value that matches the schema is expected.")]
    [InlineData("   ", "The answer is empty; one JSON value that matches the schema is expected.")]
    [InlineData("```", "The answer is empty; one JSON value that matches the schema is expected.")]
    [InlineData("Order 42.", "The answer is not JSON: ")]
    public void An_answer_that_is_not_json_says_why(string? text, string error)
    {
        var (value, errors) = OutputContract.Check(Agent(OutputMode.Validated).Output!, text);

        value.Should().BeNull();
        errors.Should().ContainSingle().Which.Should().StartWith(error);
    }

    [Fact]
    public void An_answer_that_does_not_match_the_schema_keeps_its_value_and_lists_what_is_wrong()
    {
        var (value, errors) = OutputContract.Check(Agent(OutputMode.Validated).Output!, """{"order":42}""");

        value!.Value.GetProperty("order").GetInt32().Should().Be(42);
        errors.Should().NotBeEmpty();
    }

    [Fact]
    public void A_repair_request_lists_what_is_wrong_and_asks_for_the_json_alone()
    {
        var request = OutputContract.RepairRequest(Agent(OutputMode.Validated).Output!, ["$.order: a string is expected", "$.extra: not allowed"]);

        request.Role.Should().Be(ChatRole.User);
        request.Text.Should().Be("Your answer does not match the JSON schema of 'resolution':\n- $.order: a string is expected\n- $.extra: not allowed\nReply with the corrected JSON alone, with nothing before or after it.");
    }

    [Fact]
    public void The_repairs_of_a_run_are_counted_from_its_own_marked_messages()
    {
        var run = RunId.Parse("run-1");
        StoredMessage[] history =
        [
            Stored(run, OutputContract.RepairAuthor), Stored(run, null), Stored(RunId.Parse("run-0"), OutputContract.RepairAuthor), Stored(run, OutputContract.RepairAuthor), Stored(run, "support"),
        ];

        OutputContract.RepairsIn(history, run).Should().Be(2);
    }

    [Fact]
    public void A_dry_run_is_told_in_the_instructions_and_a_real_one_is_not()
    {
        var withText = new ChatOptions { Instructions = "Help." };
        var empty = new ChatOptions();
        var real = new ChatOptions { Instructions = "Help." };

        DryRunMode.Apply(withText, Run(dryRun: true));
        DryRunMode.Apply(empty, Run(dryRun: true));
        DryRunMode.Apply(real, Run(dryRun: false));

        (withText.Instructions, empty.Instructions, real.Instructions).Should().Be(("Help.\n\n" + DryRunMode.Instruction, DryRunMode.Instruction, "Help."));
    }

    [Theory]
    [InlineData(true, ToolRisk.ReadOnly, false)]
    [InlineData(true, ToolRisk.StateChanging, true)]
    [InlineData(true, ToolRisk.Destructive, true)]
    [InlineData(false, ToolRisk.Destructive, false)]
    public void A_dry_run_skips_only_tools_with_side_effects(bool dryRun, ToolRisk risk, bool skipped) =>
        DryRunMode.Skips(Run(dryRun), risk).Should().Be(skipped);

    [Fact]
    public void A_call_a_dry_run_skips_returns_the_call_it_would_have_made() =>
        DryRunMode.Result("refund_order", JsonElement.Parse("""{"number":"42"}""")).GetRawText()
            .Should().Be("""{"status":"not executed: dry run","tool":"refund_order","arguments":{"number":"42"}}""");

    [Theory]
    [InlineData(4, true)]
    [InlineData(1, false)]
    public void Several_calls_are_asked_for_where_every_model_can_make_them_and_the_run_lets_them_run_together(int parallel, bool allowed)
    {
        var options = WithTool();

        ParallelToolGate.Apply(options, new RunLimits { MaxParallelToolCalls = parallel }, [Capable, Capable]);

        options.AllowMultipleToolCalls.Should().Be(allowed);
        ParallelToolGate.Concurrent(new RunLimits { MaxParallelToolCalls = parallel }).Should().Be(allowed);
    }

    [Fact]
    public void Nothing_is_asked_without_tools_without_a_route_or_with_a_model_that_cannot_make_several_calls()
    {
        var noTools = new ChatOptions();
        var noRoute = WithTool();
        var oneCannot = WithTool();

        ParallelToolGate.Apply(noTools, RunLimits.Default, [Capable]);
        ParallelToolGate.Apply(noRoute, RunLimits.Default, []);
        ParallelToolGate.Apply(oneCannot, RunLimits.Default, [Capable, Plain]);

        (noTools.AllowMultipleToolCalls, noRoute.AllowMultipleToolCalls, oneCannot.AllowMultipleToolCalls).Should().Be(((bool?)null, (bool?)null, (bool?)null));
    }

    [Fact]
    public void A_part_at_the_size_limit_is_allowed_and_one_above_it_is_refused_by_its_place()
    {
        var files = new FilesOptions { MaxModelPartBytes = 8 };
        ChatMessage At(int size) => new(ChatRole.User, [new TextContent("look"), new DataContent(new byte[size], "image/png")]);

        InputPartValidator.Check([At(8)], [Capable with { Capabilities = ModelCapabilities.ImageInput }], files, "support").Should().BeNull();
        var refused = InputPartValidator.Check([At(9)], null, files, "support")!;

        (refused.Code, refused.Message).Should().Be((AgentErrorCodes.FileLimitExceeded,
            "Part 2 of the input (image/png) is 9 bytes, above the 8 bytes a part that goes to a model may have (Prism:Agents:Files:MaxModelPartBytes)."));
    }

    [Fact]
    public void A_media_type_not_allowed_is_refused_by_its_place_and_text_needs_no_capability()
    {
        var files = new FilesOptions { AllowedMediaTypes = ["image/png"] };
        ChatMessage[] input = [new(ChatRole.User, [new TextContent("look"), new DataContent(new byte[1], "image/png"), new DataContent(new byte[1], "image/gif")])];

        var refused = InputPartValidator.Check(input, null, files, "support")!;

        (refused.Code, refused.Message).Should().Be((AgentErrorCodes.FileMediaTypeNotAllowed,
            "Part 3 of the input has the media type image/gif, which the deployment does not allow (Prism:Agents:Files:AllowedMediaTypes)."));
        InputPartValidator.Check([new ChatMessage(ChatRole.User, "only text")], [Plain], new FilesOptions(), "support").Should().BeNull();
    }

    private static AgentDefinition Agent(OutputMode? mode) => new()
    {
        Name = "support",
        Instructions = "Help.",
        Model = new ModelTarget.Default(ModelKind.Chat),
        Output = mode is { } m ? new OutputSchema { Name = "resolution", Schema = Schema, Mode = m } : null,
    };

    private static ModelDescriptor Model(string reference, ModelCapabilities capabilities) => new(ModelRef.Parse(reference), ModelKind.Chat, capabilities, 100_000, 4_000, null, null);

    private static ChatOptions WithTool() => new() { Tools = [AIFunctionFactory.Create(() => "x", "lookup")] };

    private static RunRecord Run(bool dryRun) => new()
    {
        Tenant = new TenantId("acme"),
        Id = RunId.Parse("run-1"),
        RootRun = RunId.Parse("run-1"),
        Session = SessionId.Parse("session-1"),
        AgentName = "support",
        AgentVersion = "1",
        ConfigHash = "hash",
        Limits = RunLimits.Default,
        DryRun = dryRun,
        StatusAt = DateTimeOffset.UnixEpoch,
        CreatedAt = DateTimeOffset.UnixEpoch,
    };

    private static StoredMessage Stored(RunId run, string? author) => new()
    {
        Tenant = new TenantId("acme"),
        Session = SessionId.Parse("session-1"),
        Seq = 1,
        Run = run,
        Role = "user",
        AuthorAgent = author,
        Content = JsonElement.Parse("{}"),
        ContentSha256 = "x",
        CreatedAt = DateTimeOffset.UnixEpoch,
    };
}
