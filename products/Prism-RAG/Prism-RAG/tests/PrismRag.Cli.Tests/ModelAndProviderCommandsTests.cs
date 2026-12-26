using System.Net;
using System.Text.Json;

namespace PrismRag.Cli.Tests;

/// <summary>
/// <c>model</c> (FR-MOD-018) and <c>provider</c> (FR-MOD-003…010) against a scripted deployment: the default model
/// used when none is named, the streamed answer and its usage, the tables a person reads, the files of the speech
/// commands, and what is refused before anything is sent.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ModelAndProviderCommandsTests : IDisposable
{
    private const string InstanceId = "0198c8f5-1b2c-7000-8000-0000000000a1";

    private const string Instances = $$"""[{"id":"{{InstanceId}}","providerId":"openai","name":"main","baseUrl":"https://api.example.com/v1","region":"eu","credentialHint":"hint-1234"},{"id":"0198c8f5-1b2c-7000-8000-0000000000a2","providerId":"openai","name":"twin"},{"id":"0198c8f5-1b2c-7000-8000-0000000000a3","providerId":"ollama","name":"TWIN"}]""";

    private const string Defaults = """[{"capability":"chat","model":"gpt@main@openai"},{"capability":"embedding","model":"e@main@openai"},{"capability":"rerank","model":"r@main@openai"},{"capability":"vision","model":null}]""";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("prismrag-models-");

    public void Dispose() => _folder.Delete(recursive: true);

    private static JsonElement Json(CliResult result)
    {
        result.ExitCode.Should().Be(0, result.Error);
        using var document = JsonDocument.Parse(result.Output);
        return document.RootElement.Clone();
    }

    private static ScriptedDeployment Chat(params (string Event, string Data)[] events) =>
        new ScriptedDeployment().Json("GET /api/v1/default-models", Defaults).Events("POST /api/v1/models/chat", events);

    [Fact]
    public async Task Model_chat__streams_the_answer_of_the_default_model__then_tells_what_it_used()
    {
        using var deployment = Chat(
            ("content.delta", """{"text":"Two and "}"""),
            ("reasoning.delta", """{"text":"Adding."}"""),
            ("content.delta", """{"text":"two is four."}"""),
            ("usage", """{"usage":{"inputTokens":7,"outputTokens":5,"durationMilliseconds":1500}}"""),
            ("message.completed", """{"finishReason":"stop"}"""));
        using var cli = await deployment.SignedInAsync();

        var result = await cli.RunAsync("model chat --system Be-brief --max-output-tokens 64 What is two and two?");

        result.ExitCode.Should().Be(0, result.Error);
        result.Output.Should().Be($"Two and two is four.{Environment.NewLine}");
        result.Error.Should().Contain("gpt@main@openai: 7 tokens in, 5 out, 1.5 s");
        using var sent = JsonDocument.Parse(deployment.Requests.Last().Body);
        sent.RootElement.GetProperty("model").GetString().Should().Be("gpt@main@openai");
        sent.RootElement.GetProperty("system").GetString().Should().Be("Be-brief");
        sent.RootElement.GetProperty("maxOutputTokens").GetInt32().Should().Be(64);
    }

    [Fact]
    public async Task Model_chat_as_json__keeps_the_reasoning__and_reads_the_prompt_from_standard_input()
    {
        using var deployment = Chat(
            ("reasoning.delta", """{"text":"Thinking."}"""),
            ("content.delta", """{"text":"Hello."}"""),
            ("usage", """{"usage":{"inputTokens":2,"outputTokens":1,"durationMilliseconds":10}}"""),
            ("message.completed", """{"finishReason":"length"}"""));
        using var cli = await deployment.SignedInAsync();

        var answer = Json(await cli.RunAsync("model chat --model other@main@openai -o json", "  Say hello  "));

        answer.GetProperty("model").GetString().Should().Be("other@main@openai");
        answer.GetProperty("reasoning").GetString().Should().Be("Thinking.");
        answer.GetProperty("finishReason").GetString().Should().Be("length");
        deployment.Routes.Should().NotContain("GET /api/v1/default-models", "a model named is used as it is");
        using var sent = JsonDocument.Parse(deployment.Requests.Last().Body);
        sent.RootElement.GetProperty("prompt").GetString().Should().Be("Say hello");
    }

    [Fact]
    public async Task Model_chat__ends_with_exit_one_when_the_answer_stops__and_says_no_usage_when_none_came()
    {
        using var stopped = Chat(("content.delta", """{"text":"Partial"}"""), ("error", """{"detail":"The provider hung up.","code":"model.unavailable"}"""));
        using var stoppedCli = await stopped.SignedInAsync();
        using var unmetered = Chat(("content.delta", """{"text":"Done"}"""), ("message.completed", """{"finishReason":"stop"}"""));
        using var unmeteredCli = await unmetered.SignedInAsync();

        var failed = await stoppedCli.RunAsync("model chat Hello");
        var stoppedJson = await stoppedCli.RunAsync("model chat Hello -o json");
        var noUsage = await unmeteredCli.RunAsync("model chat Hello");

        failed.ExitCode.Should().Be(1);
        failed.Output.Should().Be($"Partial{Environment.NewLine}");
        failed.Error.Should().Contain("The answer stopped: The provider hung up. (model.unavailable)");
        stoppedJson.ExitCode.Should().Be(1);
        stoppedJson.Output.Should().BeEmpty("a program reads no half answer");
        noUsage.Error.Should().Contain("gpt@main@openai: no usage reported");
    }

    [Fact]
    public async Task Model_chat__without_a_prompt_or_a_default_model__is_refused()
    {
        using var deployment = new ScriptedDeployment().Json("GET /api/v1/default-models", """[{"capability":"chat","model":null}]""");
        using var cli = await deployment.SignedInAsync();

        var noPrompt = await cli.RunAsync("model chat", "   ");
        var noDefault = await cli.RunAsync("model chat Hello");

        noPrompt.ExitCode.Should().Be(2);
        noPrompt.Error.Should().Contain("Give a prompt");
        noDefault.ExitCode.Should().Be(2);
        noDefault.Error.Should().Contain("The workspace has no default chat model").And.Contain("prism-rag provider default set chat");
    }

    [Fact]
    public async Task Model_embed__reads_the_lines_of_standard_input__and_shows_the_first_values_of_each_vector()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/default-models", Defaults)
            .Json("POST /api/v1/models/embed", """{"model":"e@main@openai","dimensions":5,"vectors":[[0.1,0.2,0.3,0.4,0.5],[1,2]],"usage":{"inputTokens":4,"durationMilliseconds":250}}""");
        using var cli = await deployment.SignedInAsync();

        var table = await cli.RunAsync("model embed --dimensions 5", "first line\n\nsecond line\n");
        var json = Json(await cli.RunAsync("model embed one two -o json"));
        var nothing = await cli.RunAsync("model embed", "\n \n");

        table.ExitCode.Should().Be(0, table.Error);
        table.Output.Should().Contain("first line").And.Contain("0.1000, 0.2000, 0.3000, 0.4000, …").And.Contain("1.0000, 2.0000");
        table.Error.Should().Contain("e@main@openai: 4 tokens in, 0.3 s");
        using (var sent = JsonDocument.Parse(deployment.Requests.First(request => request.Path == "/api/v1/models/embed").Body))
        {
            sent.RootElement.GetProperty("inputs").EnumerateArray().Select(input => input.GetString()).Should().Equal("first line", "second line");
            sent.RootElement.GetProperty("dimensions").GetInt32().Should().Be(5);
        }

        json.GetProperty("vectors")[0].GetArrayLength().Should().Be(5);
        json.GetProperty("usage").GetProperty("inputTokens").GetInt32().Should().Be(4);
        nothing.ExitCode.Should().Be(2);
        nothing.Error.Should().Contain("Give the texts to embed");
    }

    [Fact]
    public async Task Model_rerank__ranks_with_the_default_model__as_a_table_or_json()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/default-models", Defaults)
            .Json("POST /api/v1/models/rerank", """{"results":[{"index":1,"score":0.91234,"document":"second"},{"index":0,"score":null,"document":"first"}]}""");
        using var cli = await deployment.SignedInAsync();

        var table = await cli.RunAsync("model rerank --query leave --top-n 2 first second");
        var json = Json(await cli.RunAsync("model rerank --model mine@main@openai --query leave first second -o json"));

        table.ExitCode.Should().Be(0, table.Error);
        table.Output.Should().Contain("0.912").And.Contain("second");
        using (var sent = JsonDocument.Parse(deployment.Requests.First(request => request.Path == "/api/v1/models/rerank").Body))
        {
            sent.RootElement.GetProperty("model").GetString().Should().Be("r@main@openai");
            sent.RootElement.GetProperty("topN").GetInt32().Should().Be(2);
        }

        json.GetProperty("results").GetArrayLength().Should().Be(2);
        deployment.Requests.Last().Body.Should().Contain("mine@main@openai");
    }

    [Fact]
    public async Task Model_transcribe__sends_the_audio_with_its_type_the_model_and_the_language__and_refuses_a_missing_file()
    {
        var audio = Path.Combine(_folder.FullName, "meeting.mp3");
        await File.WriteAllBytesAsync(audio, [1, 2, 3], TestContext.Current.CancellationToken);
        using var deployment = new ScriptedDeployment().Json("POST /api/v1/speech/transcriptions", """{"text":"Hello there."}""");
        using var cli = await deployment.SignedInAsync();

        var plain = await cli.RunAsync($"model transcribe {audio}");
        var named = await cli.RunAsync($"model transcribe {audio} --model whisper@main@openai --language en");
        var missing = await cli.RunAsync($"model transcribe {Path.Combine(_folder.FullName, "absent.wav")}");

        plain.Output.Trim().Should().Be("Hello there.");
        deployment.Requests[0].Query.Should().BeEmpty();
        deployment.Requests[0].ContentType.Should().Be("audio/mpeg");
        named.ExitCode.Should().Be(0, named.Error);
        deployment.Requests[1].Query.Should().Be("?model=whisper%40main%40openai&language=en");
        missing.ExitCode.Should().Be(2);
        missing.Error.Should().Contain("There is no file");
        deployment.Requests.Should().HaveCount(2);
    }

    [Theory]
    [InlineData(".wav", "audio/wav")]
    [InlineData(".MP3", "audio/mpeg")]
    [InlineData(".ogg", "audio/ogg")]
    [InlineData(".oga", "audio/ogg")]
    [InlineData(".opus", "audio/ogg")]
    [InlineData(".webm", "audio/webm")]
    [InlineData(".mp4", "audio/mp4")]
    [InlineData(".m4a", "audio/mp4")]
    [InlineData(".flac", "application/octet-stream")]
    [InlineData("", "application/octet-stream")]
    public void The_type_of_an_audio_file__follows_its_extension(string extension, string mediaType) =>
        ModelCommands.AudioType(extension).Should().Be(mediaType);

    [Fact]
    public async Task Model_speak__writes_the_audio_to_the_file__and_reports_a_refusal_with_its_status()
    {
        var target = Path.Combine(_folder.FullName, "hello.mp3");
        var unknown = Path.Combine(_folder.FullName, "hello.raw");
        using var deployment = new ScriptedDeployment().Bytes("POST /api/v1/speech/synthesis", [9, 8, 7, 6], "audio/mpeg");
        using var cli = await deployment.SignedInAsync();

        var written = await cli.RunAsync($"model speak Hello there --voice alloy --out {target}");
        var json = Json(await cli.RunAsync($"model speak --out {unknown} -o json", "From standard input"));
        deployment.Text("POST /api/v1/speech/synthesis", "The voice is unknown.", HttpStatusCode.BadRequest);
        var refused = await cli.RunAsync($"model speak Hello --out {target}");

        written.ExitCode.Should().Be(0, written.Error);
        written.Output.Should().Contain($"Wrote 4 bytes of audio/mpeg to {target}.");
        (await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken)).Should().Equal(9, 8, 7, 6);
        using (var sent = JsonDocument.Parse(deployment.Requests[0].Body))
        {
            sent.RootElement.GetProperty("text").GetString().Should().Be("Hello there");
            sent.RootElement.GetProperty("voice").GetString().Should().Be("alloy");
            sent.RootElement.GetProperty("mediaType").GetString().Should().Be("audio/mpeg");
        }

        json.GetProperty("bytes").GetInt64().Should().Be(4);
        using (var sent = JsonDocument.Parse(deployment.Requests[1].Body))
        {
            sent.RootElement.GetProperty("mediaType").ValueKind.Should().Be(JsonValueKind.Null, "an extension of no known format lets the deployment choose");
            sent.RootElement.GetProperty("text").GetString().Should().Be("From standard input");
        }

        refused.ExitCode.Should().Be(1);
        refused.Error.Should().Contain("The speech was not made (400): The voice is unknown.");
    }

    [Fact]
    public async Task Provider_catalog_and_instance_list__are_tables_for_a_person()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/model-providers", """[{"id":"openai","displayName":"OpenAI","capabilities":["chat","embedding"],"regions":["eu","us"]},{"id":"ollama","displayName":"Ollama"}]""")
            .Json("GET /api/v1/provider-instances", Instances);
        using var cli = await deployment.SignedInAsync();

        var catalog = await cli.RunAsync("provider catalog");
        var instances = await cli.RunAsync("provider instance list");

        catalog.Output.Should().Contain("OpenAI").And.Contain("chat, embedding").And.Contain("eu, us").And.Contain("Ollama");
        instances.Output.Should().Contain(InstanceId).And.Contain("https://api.example.com/v1").And.Contain("hint-1234");
    }

    [Fact]
    public async Task An_instance__is_found_by_its_id__and_a_name_two_share_must_be_given_as_an_id()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/provider-instances", Instances)
            .Json($"POST /api/v1/provider-instances/{InstanceId}/check", """{"succeeded":true,"message":null,"latencyMilliseconds":42.4}""");
        using var cli = await deployment.SignedInAsync();

        var byId = await cli.RunAsync($"provider instance check {InstanceId}");
        var shared = await cli.RunAsync("provider instance check twin");
        var unknownId = await cli.RunAsync("provider instance check 0198c8f5-1b2c-7000-8000-0000000000ff");

        byId.Output.Should().Contain("main answered in 42 ms.");
        shared.ExitCode.Should().Be(2);
        shared.Error.Should().Contain("Several instances are named 'twin'");
        unknownId.ExitCode.Should().Be(1);
        unknownId.Error.Should().Contain("The workspace has no provider instance '0198c8f5-1b2c-7000-8000-0000000000ff'");
    }

    [Fact]
    public async Task Provider_instance_add__sends_the_address_region_and_settings()
    {
        using var deployment = new ScriptedDeployment()
            .Json("POST /api/v1/provider-instances", $$"""{"id":"{{InstanceId}}","providerId":"openai","name":"main","credentialHint":"hint-1234"}""", HttpStatusCode.Created);
        using var cli = await deployment.SignedInAsync();

        var added = Json(await cli.RunAsync("provider instance add openai --name main --base-url https://api.example.com/v1 --region eu --setting organisation=acme --setting mode=a=b -o json"));

        added.GetProperty("credential").GetString().Should().Be("hint-1234");
        using var sent = JsonDocument.Parse(deployment.Requests.Single().Body);
        sent.RootElement.GetProperty("baseUrl").GetString().Should().Be("https://api.example.com/v1");
        sent.RootElement.GetProperty("region").GetString().Should().Be("eu");
        sent.RootElement.GetProperty("settings").GetProperty("organisation").GetString().Should().Be("acme");
        sent.RootElement.GetProperty("settings").GetProperty("mode").GetString().Should().Be("a=b", "only the first equals sign splits a setting");
    }

    [Theory]
    [InlineData("api.example.com")]
    [InlineData("ftp://api.example.com")]
    public async Task Provider_instance_add__refuses_a_base_url_that_is_not_a_web_address(string address)
    {
        using var deployment = new ScriptedDeployment();
        using var cli = await deployment.SignedInAsync();

        var result = await cli.RunAsync($"provider instance add openai --name main --base-url {address}");

        result.ExitCode.Should().NotBe(0);
        result.Error.Should().Contain($"'{address}' is not the address of a provider");
        deployment.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Provider_models__list_marks_stale_models__and_removing_needs_yes()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/provider-instances", Instances)
            .Json($"GET /api/v1/provider-instances/{InstanceId}/models", """[{"reference":"gpt@main@openai","name":"gpt","source":"discovered","enabled":true,"stale":true,"capabilities":["chat","tools"],"contextWindow":128000},{"reference":"old@main@openai","name":"old","source":"manual","enabled":false}]""")
            .Json($"PATCH /api/v1/provider-instances/{InstanceId}/models/old", """{"reference":"old@main@openai","enabled":true}""");
        using var cli = await deployment.SignedInAsync();

        var table = await cli.RunAsync("provider models list main");
        var enabled = await cli.RunAsync("provider models enable main old");
        var refused = await cli.RunAsync("provider models remove main old");

        table.Output.Should().Contain("discovered (stale)").And.Contain("chat, tools").And.Contain("128000").And.Contain("manual");
        deployment.Requests[1].Query.Should().Be("?refresh=false");
        enabled.Output.Should().Contain("Enabled old@main@openai.");
        refused.ExitCode.Should().Be(2);
        refused.Error.Should().Contain("Pass --yes to remove the model without a prompt.");
        deployment.Routes.Should().NotContain(route => route.StartsWith("DELETE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Provider_instance_remove__needs_yes__and_default_get_shows_a_capability_without_a_model()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/provider-instances", Instances)
            .Json("GET /api/v1/default-models", Defaults);
        using var cli = await deployment.SignedInAsync();

        var refused = await cli.RunAsync("provider instance remove main");
        var defaults = await cli.RunAsync("provider default get");

        refused.ExitCode.Should().Be(2);
        refused.Error.Should().Contain("Pass --yes to remove the instance without a prompt.");
        defaults.Output.Should().Contain("gpt@main@openai").And.Contain("vision").And.Contain("(none)");
    }
}
