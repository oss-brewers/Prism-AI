using System.Text.Json;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Cli.Tests;

/// <summary>
/// The model commands against the API host on a test server, with the scripted provider in its echo mode: an instance
/// is added and checked, its models listed and changed, a default set, and the playground streams an answer.
/// </summary>
[Trait("Category", "Component")]
[Collection(CliDatabaseCollection.Name)]
public sealed class ProviderCommandsTests(PostgresFixture server)
{
    private const string Email = "models-operator@example.com";

    private static JsonElement Json(CliResult result)
    {
        result.ExitCode.Should().Be(0, result.Error);
        using var document = JsonDocument.Parse(result.Output);
        return document.RootElement.Clone();
    }

    private static async Task<CliRunner> SignedInAsync(ApiTestHost host)
    {
        var cli = new CliRunner(host.CreateHandler);
        var address = host.Address.ToString().TrimEnd('/');
        (await cli.RunAsync($"admin bootstrap --server {address} --code {ApiTestHost.BootstrapCode} --email {Email} --display-name Operator --password-stdin", ApiTestHost.Password)).ExitCode.Should().Be(0);
        (await cli.RunAsync($"auth login --email {Email} --password-stdin", ApiTestHost.Password)).ExitCode.Should().Be(0);
        return cli;
    }

    [Fact]
    public async Task Add_an_instance_then_check_it_list_its_models_set_a_default__and_model_chat_streams_the_answer()
    {
        await using var host = await ApiTestHost.StartAsync(server, cancellationToken: TestContext.Current.CancellationToken);
        using var cli = await SignedInAsync(host);
        var reference = $"{ScriptedModelProvider.ChatModel}@main@{ScriptedModelProvider.ProviderId}";

        Json(await cli.RunAsync("provider catalog -o json")).EnumerateArray().Should().Contain(provider => provider.GetProperty("id").GetString() == ScriptedModelProvider.ProviderId);
        var added = await cli.RunAsync($"provider instance add {ScriptedModelProvider.ProviderId} --name main --setting mode=echo --api-key-stdin", ScriptedModelProvider.ValidKey);
        added.ExitCode.Should().Be(0, added.Error);
        added.Output.Should().Contain("prism-rag provider instance check main").And.NotContain(ScriptedModelProvider.ValidKey);
        (await cli.RunAsync("provider instance check main")).Output.Should().Contain("main answered in");
        Json(await cli.RunAsync("provider instance list -o json")).EnumerateArray().Single().GetProperty("credential").GetString().Should().NotContain(ScriptedModelProvider.ValidKey);

        var models = Json(await cli.RunAsync("provider models list main --refresh -o json"));
        models.EnumerateArray().Select(model => model.GetProperty("name").GetString()).Should().Contain([ScriptedModelProvider.ChatModel, ScriptedModelProvider.EmbeddingModel]);
        Json(await cli.RunAsync($"provider models disable main {ScriptedModelProvider.EmbeddingModel} -o json")).GetProperty("enabled").GetBoolean().Should().BeFalse();
        Json(await cli.RunAsync($"provider models enable main {ScriptedModelProvider.EmbeddingModel} -o json")).GetProperty("enabled").GetBoolean().Should().BeTrue();
        (await cli.RunAsync("provider models add main hand-made --capability chat --context-window 4096")).Output.Should().Contain("hand-made@main@scripted");
        (await cli.RunAsync("provider models remove main hand-made --yes")).ExitCode.Should().Be(0);

        (await cli.RunAsync($"provider default set chat {reference}")).Output.Should().Contain($"The default chat model is now {reference}.");
        Json(await cli.RunAsync("provider default get -o json")).EnumerateArray().Should().Contain(item => item.GetProperty("capability").GetString() == "chat" && item.GetProperty("model").GetString() == reference);

        var chat = await cli.RunAsync("model chat What is two and two?");
        chat.ExitCode.Should().Be(0, chat.Error);
        chat.Output.Should().Be($"You said: What is two and two?{Environment.NewLine}", "the default chat model is used, and its answer is streamed to standard output");
        chat.Error.Should().Contain(reference).And.Contain("tokens in");
        var answered = Json(await cli.RunAsync("model chat --model " + reference + " -o json", "From standard input"));
        answered.GetProperty("text").GetString().Should().Be("You said: From standard input");
        answered.GetProperty("finishReason").GetString().Should().Be("stop");
        answered.GetProperty("usage").GetProperty("outputTokens").GetInt64().Should().BeGreaterThan(0);

        var embedded = Json(await cli.RunAsync($"model embed --model {ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId} first second -o json"));
        embedded.GetProperty("dimensions").GetInt32().Should().Be(64);
        embedded.GetProperty("vectors").GetArrayLength().Should().Be(2);
        (await cli.RunAsync($"model embed --model {ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId} one")).Output.Should().Contain("64");

        (await cli.RunAsync("provider default reset chat")).ExitCode.Should().Be(0);
        var noDefault = await cli.RunAsync("model chat Hello");
        noDefault.ExitCode.Should().Be(2);
        noDefault.Error.Should().Contain("prism-rag provider default set chat");
        (await cli.RunAsync("provider instance remove main --yes")).Output.Should().Contain("Removed the instance main.");
        (await cli.RunAsync("provider instance check main")).Error.Should().Contain("The workspace has no provider instance 'main'");
    }

    [Fact]
    public async Task A_provider_that_fails__is_reported_with_its_code__and_nothing_is_removed_unasked()
    {
        await using var host = await ApiTestHost.StartAsync(server, cancellationToken: TestContext.Current.CancellationToken);
        using var cli = await SignedInAsync(host);
        (await cli.RunAsync($"provider instance add {ScriptedModelProvider.ProviderId} --name down --setting mode=down --api-key-stdin", ScriptedModelProvider.ValidKey)).ExitCode.Should().Be(0);
        (await cli.RunAsync($"provider instance add {ScriptedModelProvider.ProviderId} --name refused --api-key-stdin", "wrong-key")).ExitCode.Should().Be(0);

        var failed = await cli.RunAsync($"model chat --model {ScriptedModelProvider.ChatModel}@down@{ScriptedModelProvider.ProviderId} Hello");
        var refused = await cli.RunAsync("provider instance check refused");
        var unasked = await cli.RunAsync("provider instance remove down");
        var badSetting = await cli.RunAsync($"provider instance add {ScriptedModelProvider.ProviderId} --name other --setting broken");

        failed.ExitCode.Should().Be(1);
        failed.Error.Should().Contain("model.unavailable");
        refused.ExitCode.Should().Be(1);
        refused.Output.Should().Contain("refused could not be reached");
        unasked.ExitCode.Should().Be(2);
        unasked.Error.Should().Contain("--yes");
        badSetting.ExitCode.Should().Be(2);
        badSetting.Error.Should().Contain("name=value");
    }
}
