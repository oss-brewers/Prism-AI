using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tools;
using Prism.Agents.Tools.Results;
using static Prism.Agents.Tests.Runtime.Steppers;
using static Prism.Agents.Tests.ToolCalls.ExecutionRigs;
using IRedactor = Prism.Agents.Security.IRedactor;
using SecretValue = Prism.Gateway.Hosting.SecretValue;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.4: the limit of a result (design 06, section 5; TOOL-8). A result under its limit reaches the model unchanged; above it, the
/// tool's overflow decides: truncated with a line that says how much was cut, or stored in the file store with a reference the model reads.
/// The limit counts the bytes of the serialised form, a binary result is stored and never inlined, every credential value revealed in the
/// process is masked, and the host's redactor sees results only where the deployment asks.</summary>
[Trait("Category", "Component")]
public sealed class ToolResultLimitTests
{
    [Fact]
    public async Task A_result_under_the_limit_is_unchanged()
    {
        await using var rig = await ToolRigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")], find: o => o.MaxResultBytes = 64, finds: [new { number = "42", status = "shipped" }]);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.Truncated, call.ResultFile).Should().Be((false, null));
        call.Result!.Value.GetRawText().Should().Be("""{"number":"42","status":"shipped"}""");
    }

    [Fact]
    public async Task A_result_above_the_limit_is_truncated_with_the_marker()
    {
        var segment = new TestSegment();
        var text = "HEAD" + new string('a', 996) + new string('z', 996) + "TAIL";
        await using var rig = await ToolRigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")], find: o => o.MaxResultBytes = 400, finds: [text]);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor, segment);

        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        call.Truncated.Should().BeTrue();
        var result = call.Result!.Value.GetString()!;
        result.Should().StartWith("HEAD").And.EndWith("TAIL").And.Contain("bytes of the result were left out: it was 2002 bytes, over the limit of 400");
        Encoding.UTF8.GetByteCount(result.Split('\n')[0]).Should().BeLessThanOrEqualTo(300, "three quarters of the allowance are kept at the head");
        Encoding.UTF8.GetByteCount(result.Split('\n')[^1]).Should().BeLessThanOrEqualTo(100, "a quarter at the tail");
        segment.Events.OfType<ToolCompletedEvent>().Single().Truncated.Should().BeTrue("tool.completed carries the flag");
        (await rig.ResultTextAsync(cursor, "c1")).Should().Be(result, "the history holds what the journal recorded");
    }

    [Fact]
    public async Task A_result_above_the_limit_with_Store_is_stored_and_referenced()
    {
        var text = "START " + new string('b', 2000) + " END";
        await using var rig = await ToolRigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")],
            find: o => { o.MaxResultBytes = 200; o.OnOverflow = ResultOverflow.Store; }, finds: [text]);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        call.ResultFile.Should().NotBeNull();
        var file = call.ResultFile!.Value;
        call.Truncated.Should().BeTrue("the model reads only the start of it");
        call.Result!.Value.GetString().Should().StartWith("START ").And.Contain($"stored as the file {file}").And.Contain("2012 bytes, over the limit of 200").And.NotContain(" END");
        var files = rig.Get<IFileStore>();
        var record = (await files.GetAsync(cursor.Tenant, file, Ct))!;
        (record.Run, record.Origin, record.MediaType).Should().Be(((RunId?)cursor.Run, FileOrigin.Tool, "application/json"));
        await using var stream = await files.OpenReadAsync(cursor.Tenant, file, Ct);
        System.Text.Json.JsonDocument.Parse(stream).RootElement.GetString().Should().Be(text, "the whole result is in the file");
        (await files.GetAsync(new TenantId("another"), file, Ct)).Should().BeNull("the file is readable by the run's tenant only");
    }

    [Fact]
    public async Task The_limit_counts_bytes_of_the_serialised_form()
    {
        await using var rig = await ToolRigAsync([ScriptedSteps.ToolCalls(("find_order", new { number = "1" }, "c1"), ("find_order", new { number = "2" }, "c2")), ScriptedSteps.Answer("Done.")],
            find: o => o.MaxResultBytes = 100, finds: [new string('a', 98), new string('é', 60)]);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var calls = (await rig.StepAsync(cursor, 0))!.Calls.OrderBy(c => c.Ordinal).ToList();
        calls[0].Truncated.Should().BeFalse("98 characters and two quotes are 100 bytes");
        calls[1].Truncated.Should().BeTrue("60 characters of two bytes each and two quotes are 122 bytes");
    }

    [Fact]
    public async Task A_binary_result_is_stored_and_never_inlined()
    {
        var bytes = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        var image = new ReturningTool("render_chart", _ => new DataContent(bytes, "image/png"));
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("render_chart", null, "c1"), ScriptedSteps.Answer("Here.")], a => a.AddTool(image, ToolRisk.ReadOnly));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        call.ResultFile.Should().NotBeNull();
        var file = call.ResultFile!.Value;
        call.Result!.Value.GetString().Should().Be($"[The tool returned binary content of 256 bytes (image/png). It is stored as the file {file}, and is not shown here.]");
        await using var stream = await rig.Get<IFileStore>().OpenReadAsync(cursor.Tenant, file, Ct);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, Ct);
        copy.ToArray().Should().Equal(bytes);
    }

    [Fact]
    public async Task A_byte_array_is_binary_even_when_it_is_small()
    {
        var raw = new ReturningTool("raw_bytes", _ => new byte[] { 1, 2, 3 });
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("raw_bytes", null, "c1"), ScriptedSteps.Answer("Here.")], a => a.AddTool(raw, ToolRisk.ReadOnly));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        (await rig.StepAsync(cursor, 0))!.Calls.Single().Result!.Value.GetString().Should().Contain("binary content of 3 bytes (application/octet-stream)");
    }

    [Fact]
    public async Task A_credential_revealed_in_the_process_is_masked_in_a_result()
    {
        var secret = "sk-" + Guid.NewGuid().ToString("N");
        new SecretValue(secret).Reveal();
        await using var rig = await ToolRigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")], finds: [new { header = $"Authorization: Bearer {secret}", status = "shipped" }]);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var result = (await rig.StepAsync(cursor, 0))!.Calls.Single().Result!.Value;
        result.GetRawText().Should().NotContain(secret).And.Contain("Bearer ***");
        result.GetProperty("status").GetString().Should().Be("shipped", "a masked object stays an object");
    }

    [Fact]
    public async Task The_redactor_sees_results_for_ModelCall_only_where_the_deployment_asks()
    {
        var redactor = new ModelCallRedactor();
        await using var masked = await ToolRigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            host: h => h.WithServices(s => s.AddSingleton<IRedactor>(redactor)).WithOptions(o => o.Redaction.MaskToolResults = true), finds: ["customer ana@example.com"]);
        var cursor = await masked.StartAsync();

        await masked.RunAsync(cursor);

        (await masked.StepAsync(cursor, 0))!.Calls.Single().Result!.Value.GetString().Should().Be("customer [email]");
        redactor.Purposes.Should().Contain(RedactionPurpose.ModelCall);

        var quiet = new ModelCallRedactor();
        await using var plain = await ToolRigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            host: h => h.WithServices(s => s.AddSingleton<IRedactor>(quiet)), finds: ["customer ana@example.com"]);
        var other = await plain.StartAsync();

        await plain.RunAsync(other);

        (await plain.StepAsync(other, 0))!.Calls.Single().Result!.Value.GetString().Should().Be("customer ana@example.com");
        quiet.Purposes.Should().NotContain(RedactionPurpose.ModelCall, "masking what a model is sent is off by default");
    }

    [Fact]
    public async Task A_redactor_that_fails_withholds_the_result()
    {
        await using var rig = await ToolRigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            host: h => h.WithServices(s => s.AddSingleton<IRedactor>(new ModelCallRedactor { Fails = true })).WithOptions(o => o.Redaction.MaskToolResults = true), finds: ["customer ana@example.com"]);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.State, call.ErrorCode).Should().Be((ToolCallState.Failed, AgentErrorCodes.RedactionFailed));
        call.Result!.Value.GetString().Should().StartWith("The result of the tool 'find_order' could not be checked, and it was withheld.").And.NotContain("ana@");
    }

    [Fact]
    public void Truncation_cuts_between_characters()
    {
        var text = string.Concat(Enumerable.Repeat("€", 100));

        var cut = ToolResultPolicy.Truncate(text, 40, 302);

        cut.Should().NotContain("\uFFFD", "no character is split");
        cut.Split('\n')[0].Should().MatchRegex("^€+$");
        ToolResultPolicy.Head(text, 10).Should().Be("€€€", "three characters of three bytes fit in ten");
    }

    /// <summary>A redactor that masks addresses for <see cref="RedactionPurpose.ModelCall"/> alone, and keeps the purposes it was asked for.</summary>
    private sealed class ModelCallRedactor : IRedactor
    {
        public bool Fails { get; init; }

        public ConcurrentBag<RedactionPurpose> Purposes { get; } = [];

        public string Redact(string text, RedactionContext context)
        {
            Purposes.Add(context.Purpose);
            if (context.Purpose != RedactionPurpose.ModelCall)
            {
                return text;
            }

            return Fails ? throw new InvalidOperationException("the pattern file is missing") : text.Replace("ana@example.com", "[email]", StringComparison.Ordinal);
        }
    }
}
