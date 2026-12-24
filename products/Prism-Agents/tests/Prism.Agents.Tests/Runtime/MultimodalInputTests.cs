using Microsoft.Extensions.AI;
using Prism.Agents.Hosting;
using Prism.Agents.Testing;
using Prism.Gateway;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.11: image and file inputs (design 04, sections 4 and 9.2; AGT-11). An image reaches the model as the caller gave it; a part
/// above <c>Prism:Agents:Files:MaxModelPartBytes</c>, a media type the deployment does not allow, and a part a model of the route cannot take
/// are refused before the run starts. On both paths.</summary>
[Trait("Category", "Component")]
public sealed class MultimodalInputTests
{
    public static TheoryData<bool> Paths => [false, true];

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task An_image_reaches_the_model(bool streaming)
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("A parcel.")]);
        var image = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [WithPart(new DataContent(image, "image/png"))] }, Ct);

        await rig.RunAsync(RunCursor.Start(handle.Tenant, handle.Id), streaming: streaming);

        var sent = rig.Model.Requests.Single().Messages.SelectMany(m => m.Contents).OfType<DataContent>().Single();
        (sent.MediaType, sent.Data.ToArray()).Should().BeEquivalentTo(("image/png", image));
    }

    [Fact]
    public async Task An_input_above_the_size_limit_is_refused_before_the_run_starts()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithOptions(o => o.Files.MaxModelPartBytes = 1024));

        var start = () => rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [WithPart(new DataContent(new byte[2048], "image/png"))] }, Ct).AsTask();

        var refusal = (await start.Should().ThrowAsync<RunRefusedException>()).Which;
        refusal.Error.Code.Should().Be(AgentErrorCodes.FileLimitExceeded);
        refusal.Error.Message.Should().Contain("2048").And.Contain("MaxModelPartBytes");
        rig.ModelCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_media_type_the_deployment_does_not_allow_is_refused()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithOptions(o => o.Files.AllowedMediaTypes.Add("image/png")));

        var start = () => rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [WithPart(new DataContent(new byte[8], "image/gif"))] }, Ct).AsTask();

        (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.FileMediaTypeNotAllowed);
    }

    [Theory]
    [InlineData("image/png", "does not accept images")]
    [InlineData("application/pdf", "does not accept files")]
    public async Task A_model_without_the_capability_is_refused(string mediaType, string because)
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], a => a.UseModel("scripted/blind"),
            h => h.WithModels(p => p.AddChatModel("blind", capabilities: ModelCapabilities.Tools | ModelCapabilities.Streaming)));

        var start = () => rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [WithPart(new DataContent(new byte[8], mediaType))] }, Ct).AsTask();

        var refusal = (await start.Should().ThrowAsync<RunRefusedException>()).Which;
        refusal.Error.Code.Should().Be(AgentErrorCodes.ModelCapabilityMissing);
        refusal.Error.Message.Should().Contain("scripted/blind").And.Contain(because);
    }

    [Fact]
    public async Task An_image_by_reference_needs_the_capability_too()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], a => a.UseModel("scripted/blind"),
            h => h.WithModels(p => p.AddChatModel("blind", capabilities: ModelCapabilities.Tools)));

        var start = () => rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [WithPart(new UriContent(new Uri("https://example.test/parcel.jpg"), "image/jpeg"))] }, Ct).AsTask();

        (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error.Message.Should().Contain("does not accept images");
    }

    private static ChatMessage WithPart(AIContent part) => new(ChatRole.User, [new TextContent("What is this?"), part]);
}
