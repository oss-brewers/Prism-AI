using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>Design 04, section 9.2 and design 07, section 1 (AGT-11): a part of a run's input above 64 KiB is written to the file store, and the
/// stored message keeps a reference, so history never carries the body; the bytes are loaded again whenever a model is called, by every process
/// that advances the run and by a later run of the session. A start that keeps no run removes the files it wrote.</summary>
[Trait("Category", "Component")]
public sealed class LargeInputPartTests
{
    private const int Large = (64 * 1024) + 1;

    public static TheoryData<bool> Paths => [false, true];

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task A_part_above_64_KiB_is_a_file_with_a_reference_in_history_and_the_model_receives_its_bytes(bool streaming)
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("A parcel.")]);
        var image = Bytes(Large);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [WithPart(new DataContent(image, "image/png") { Name = "parcel.png" })] }, Ct);
        var cursor = RunCursor.Start(handle.Tenant, handle.Id);

        await rig.RunAsync(cursor, streaming: streaming);

        var history = await rig.HistoryAsync(cursor);
        var parts = history[0].Contents;
        parts.OfType<DataContent>().Should().BeEmpty("history never carries the body");
        var reference = parts.OfType<HostedFileContent>().Single();
        (reference.MediaType, reference.Name, reference.SizeInBytes).Should().Be(("image/png", "parcel.png", (long?)Large));
        reference.AdditionalProperties!.Should().ContainKey(InputPartFiles.MarkerKey);

        var files = rig.Host.Services.GetRequiredService<IFileStore>();
        var file = (await files.GetAsync(handle.Tenant, new FileId(reference.FileId), Ct))!;
        var run = await rig.RecordAsync(cursor);
        (file.Origin, file.Run, file.Session, file.SizeBytes).Should().Be((FileOrigin.Input, (RunId?)handle.Id, (SessionId?)run.Session, (long)Large));

        var sent = rig.Model.Requests.Single().Messages.SelectMany(m => m.Contents).ToList();
        sent.OfType<HostedFileContent>().Should().BeEmpty("the model is given the bytes, not the reference");
        var data = sent.OfType<DataContent>().Single();
        (data.MediaType, data.Name).Should().Be(("image/png", "parcel.png"));
        data.Data.ToArray().Should().Equal(image);
    }

    [Fact]
    public async Task A_part_of_64_KiB_or_less_stays_in_the_message()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("A parcel.")]);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [WithPart(new DataContent(Bytes(64 * 1024), "image/png"))] }, Ct);
        var cursor = RunCursor.Start(handle.Tenant, handle.Id);

        await rig.RunAsync(cursor);

        (await rig.HistoryAsync(cursor))[0].Contents.OfType<DataContent>().Single().Data.Length.Should().Be(64 * 1024);
        var listed = await rig.Host.Services.GetRequiredService<IFileStore>().ListAsync(handle.Tenant, new FileQuery { Run = handle.Id }, Ct);
        listed.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Every_step_of_every_process_and_a_later_run_of_the_session_give_the_model_the_bytes()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { id = "42" }), ScriptedSteps.Answer("Shipped."), ScriptedSteps.Answer("Still shipped.")]);
        var image = Bytes(Large);
        var first = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [WithPart(new DataContent(image, "image/png"))] }, Ct);

        // Each step is taken by a new stepper, as a process that resumes the run would.
        await rig.RunAsync(RunCursor.Start(first.Tenant, first.Id));
        var session = (await rig.RecordAsync(RunCursor.Start(first.Tenant, first.Id))).Session;
        var second = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Session = session, Input = [Ask("And now?")] }, Ct);
        await rig.RunAsync(RunCursor.Start(second.Tenant, second.Id));

        rig.Model.Requests.Should().HaveCount(3);
        foreach (var request in rig.Model.Requests)
        {
            request.Messages.SelectMany(m => m.Contents).OfType<DataContent>().Single().Data.ToArray().Should().Equal(image);
        }
    }

    [Fact]
    public async Task A_file_that_is_gone_reaches_the_model_as_a_text_that_says_so()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("I cannot see it.")]);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [WithPart(new DataContent(Bytes(Large), "image/png") { Name = "parcel.png" })] }, Ct);
        var cursor = RunCursor.Start(handle.Tenant, handle.Id);
        var files = rig.Host.Services.GetRequiredService<IFileStore>();
        var listed = await files.ListAsync(handle.Tenant, new FileQuery { Run = handle.Id }, Ct);
        await files.DeleteAsync(handle.Tenant, listed.Items.Single().Id, Ct);

        var outcomes = await rig.RunAsync(cursor);

        outcomes[^1].Should().BeOfType<StepOutcome.Finished>();
        var sent = rig.Model.Requests.Single().Messages.SelectMany(m => m.Contents).ToList();
        sent.OfType<DataContent>().Should().BeEmpty();
        sent.OfType<TextContent>().Should().Contain(t => t.Text.Contains("parcel.png", StringComparison.Ordinal) && t.Text.Contains("no longer available", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_start_the_quota_refuses_leaves_no_file()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        await rig.Host.Services.GetRequiredService<ITenantStore>().WriteQuotaAsync(rig.Host.Tenant, new QuotaLimit(QuotaKind.ConcurrentRuns, 0), Ct);

        var start = () => rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [WithPart(new DataContent(Bytes(Large), "image/png"))] }, Ct).AsTask();

        (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.QuotaExceeded);
        var listed = await rig.Host.Services.GetRequiredService<IFileStore>().ListAsync(rig.Host.Tenant, new FileQuery(), Ct);
        listed.Items.Should().BeEmpty("a refused start keeps nothing of its input");
    }

    [Fact]
    public async Task A_part_the_file_store_refuses_refuses_the_start_and_keeps_no_run()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithOptions(o => o.Files.MaxFileBytes = 100 * 1024));

        var start = () => rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [WithPart(new DataContent(Bytes(200 * 1024), "image/png"))] }, Ct).AsTask();

        (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.FileLimitExceeded);
        rig.ModelCalls.Should().Be(0);
        var listed = await rig.Host.Services.GetRequiredService<IFileStore>().ListAsync(rig.Host.Tenant, new FileQuery(), Ct);
        listed.Items.Should().BeEmpty();
    }

    private static byte[] Bytes(int count)
    {
        var bytes = new byte[count];
        for (var i = 0; i < count; i++)
        {
            bytes[i] = (byte)(i % 251);
        }

        return bytes;
    }

    private static ChatMessage WithPart(AIContent part) => new(ChatRole.User, [new TextContent("What is this?"), part]);
}
