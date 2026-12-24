using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Api.OpenAICompat;
using PrismRag.Testing.Models;

namespace PrismRag.Api.Tests.OpenAICompat;

/// <summary>A model of the workspace called directly, as <c>model@instance@provider</c> (FR-API-010).</summary>
[Trait("Category", "Component")]
[Collection(OpenAIDatabaseCollection.Name)]
public sealed class RawModelCompletionTests : IClassFixture<OpenAIHost>, IDisposable
{
    private readonly OpenAIHost _fixture;

    public RawModelCompletionTests(OpenAIHost fixture)
    {
        _fixture = fixture;
        fixture.Script.Reset();
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _fixture.Script.Features.Remove(RawModelCompletionAdapter.Feature);
        _fixture.Script.Reset();
    }

    [Fact]
    public async Task A_tool_call__comes_back_to_the_caller__and_its_result_goes_to_the_model_with_the_tools()
    {
        _fixture.Script.Features.Add(RawModelCompletionAdapter.Feature);
        var calling = new ScriptedChatClient().CallTool("get_weather", new Dictionary<string, object?> { ["city"] = "Paris" }, "call_1");
        var answering = new ScriptedChatClient().Reply("It is sunny in Paris.");
        _fixture.Script.Chats.Enqueue(calling);
        _fixture.Script.Chats.Enqueue(answering);
        var tools = new[] { new { type = "function", function = new { name = "get_weather", description = "The weather in a city.", parameters = new { type = "object", properties = new { city = new { type = "string" } }, required = new[] { "city" } } } } };

        var (status, _, body) = await _fixture.ChatAsync(new { model = OpenAIHost.ChatModel, messages = new object[] { new { role = "system", content = "Be brief." }, new { role = "user", content = "Weather in Paris?" } }, tools, tool_choice = "auto", parallel_tool_calls = false });
        var first = JsonDocument.Parse(body).RootElement;
        var call = first.GetProperty("choices")[0].GetProperty("message").GetProperty("tool_calls")[0];
        var (_, _, second) = await _fixture.ChatAsync(new
        {
            model = OpenAIHost.ChatModel,
            messages = new object[]
            {
                new { role = "user", content = "Weather in Paris?" },
                new { role = "assistant", content = (string?)null, tool_calls = new[] { new { id = call.GetProperty("id").GetString(), type = "function", function = new { name = "get_weather", arguments = call.GetProperty("function").GetProperty("arguments").GetString() } } } },
                new { role = "tool", tool_call_id = call.GetProperty("id").GetString(), content = "Sunny, 24 degrees." },
            },
            tools,
            tool_choice = new { type = "function", function = new { name = "get_weather" } },
        });

        status.Should().Be(HttpStatusCode.OK, body);
        first.GetProperty("model").GetString().Should().Be(OpenAIHost.ChatModel);
        first.GetProperty("choices")[0].GetProperty("finish_reason").GetString().Should().Be("tool_calls");
        call.GetProperty("id").GetString().Should().Be("call_1");
        call.GetProperty("function").GetProperty("name").GetString().Should().Be("get_weather");
        JsonDocument.Parse(call.GetProperty("function").GetProperty("arguments").GetString()!).RootElement.GetProperty("city").GetString().Should().Be("Paris");
        var asked = calling.Requests.Single();
        asked.Options!.Tools.Should().ContainSingle().Which.Name.Should().Be("get_weather");
        asked.Options.AllowMultipleToolCalls.Should().BeFalse();
        asked.Messages[0].Role.Should().Be(ChatRole.System);
        JsonDocument.Parse(second).RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString().Should().Be("It is sunny in Paris.");
        var followed = answering.Requests.Single();
        followed.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Should().ContainSingle().Which.CallId.Should().Be("call_1");
        followed.Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Should().ContainSingle().Which.Result.Should().Be("Sunny, 24 degrees.");
        followed.Options!.ToolMode.Should().Be(ChatToolMode.RequireSpecific("get_weather"));
    }

    [Fact]
    public async Task A_stream__has_the_text_and_the_tool_calls_as_chunks__and_the_options_reach_the_model()
    {
        _fixture.Script.Features.Add(RawModelCompletionAdapter.Feature);
        var streaming = new ScriptedChatClient().ReplyStreaming("{\"a\":", "1}");
        var calling = new ScriptedChatClient().CallTool("lookup", new Dictionary<string, object?> { ["q"] = "x" }, "call_9");
        _fixture.Script.Chats.Enqueue(streaming);
        _fixture.Script.Chats.Enqueue(calling);
        var schema = new { type = "object", properties = new { a = new { type = "integer" } } };

        var (status, _, body) = await _fixture.ChatAsync(new
        {
            model = OpenAIHost.ChatModel,
            messages = new object[] { new { role = "user", content = new object[] { new { type = "text", text = "Give JSON" }, new { type = "image_url", image_url = new { url = "https://example.com/a.png" } } } } },
            stream = true,
            stream_options = new { include_usage = true },
            temperature = 0.2,
            top_p = 0.9,
            max_tokens = 50,
            seed = 7,
            stop = new[] { "END" },
            response_format = new { type = "json_schema", json_schema = new { name = "answer", schema } },
        });
        var (_, _, called) = await _fixture.ChatAsync(new { model = OpenAIHost.ChatModel, messages = new[] { new { role = "user", content = "Look up x" } }, stream = true, tools = new[] { new { type = "function", function = new { name = "lookup" } } }, tool_choice = "required", response_format = new { type = "json_object" } });
        var chunks = OpenAIHost.Chunks(body, out var done);
        var calledChunks = OpenAIHost.Chunks(called, out _);

        status.Should().Be(HttpStatusCode.OK, body);
        done.Should().BeTrue();
        string.Concat(chunks.Where(chunk => chunk.GetProperty("choices").GetArrayLength() > 0 && chunk.GetProperty("choices")[0].GetProperty("delta").TryGetProperty("content", out _))
            .Select(chunk => chunk.GetProperty("choices")[0].GetProperty("delta").GetProperty("content").GetString())).Should().Be("{\"a\":1}");
        chunks.Last(chunk => chunk.GetProperty("choices").GetArrayLength() > 0).GetProperty("choices")[0].GetProperty("finish_reason").GetString().Should().Be("stop");
        chunks[^1].GetProperty("usage").GetProperty("total_tokens").GetInt64().Should().BePositive();
        var options = streaming.Requests.Single().Options!;
        options.Temperature.Should().BeApproximately(0.2f, 0.001f);
        options.TopP.Should().BeApproximately(0.9f, 0.001f);
        options.MaxOutputTokens.Should().Be(50);
        options.Seed.Should().Be(7);
        options.StopSequences.Should().Equal("END");
        options.ResponseFormat.Should().BeOfType<ChatResponseFormatJson>().Which.SchemaName.Should().Be("answer");
        streaming.Requests.Single().Messages.Single().Contents.Should().HaveCount(2);
        var toolChunk = calledChunks.Single(chunk => chunk.GetProperty("choices").GetArrayLength() > 0 && chunk.GetProperty("choices")[0].GetProperty("delta").TryGetProperty("tool_calls", out _));
        toolChunk.GetProperty("choices")[0].GetProperty("delta").GetProperty("tool_calls")[0].GetProperty("function").GetProperty("name").GetString().Should().Be("lookup");
        calledChunks.Last(chunk => chunk.GetProperty("choices").GetArrayLength() > 0).GetProperty("choices")[0].GetProperty("finish_reason").GetString().Should().Be("tool_calls");
        calling.Requests.Single().Options!.ToolMode.Should().Be(ChatToolMode.RequireAny);
        calling.Requests.Single().Options!.ResponseFormat.Should().Be(ChatResponseFormat.Json);
    }

    [Fact]
    public async Task A_call__goes_through_the_gateway__and_is_metered_under_the_caller()
    {
        var (status, _, body) = await _fixture.ChatAsync(new { model = OpenAIHost.EchoModel, messages = new[] { new { role = "user", content = "Echo this" } } });
        var answer = JsonDocument.Parse(body).RootElement;
        var metered = await MeteredAsync(RawModelCompletionAdapter.Feature);

        status.Should().Be(HttpStatusCode.OK, body);
        answer.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString().Should().Contain("Echo this");
        answer.GetProperty("usage").GetProperty("total_tokens").GetInt64().Should().BePositive();
        metered.User.Should().Be(_fixture.Owner);
        metered.Model.Should().Be(ScriptedModelProvider.ChatModel);
        metered.Instance.Should().Be("echo");
    }

    [Fact]
    public async Task A_model_not_in_the_workspace__is_404__and_a_bad_request_or_a_failing_model_is_an_openai_error()
    {
        _fixture.Script.Features.Add(RawModelCompletionAdapter.Feature);
        _fixture.Script.Chats.Enqueue(new ScriptedChatClient().Throw(new PrismRag.Abstractions.Errors.TransientPortException("Down.")));
        _fixture.Script.Chats.Enqueue(new ScriptedChatClient().Throw(new PrismRag.Abstractions.Errors.TransientPortException("Down.")));
        var messages = new[] { new { role = "user", content = "Hi" } };

        var (failing, _, failingBody) = await _fixture.ChatAsync(new { model = OpenAIHost.ChatModel, messages });
        var (streamFailing, _, streamBody) = await _fixture.ChatAsync(new { model = OpenAIHost.ChatModel, messages, stream = true });
        _fixture.Script.Features.Remove(RawModelCompletionAdapter.Feature);
        var (unknown, _, unknownBody) = await _fixture.ChatAsync(new { model = $"no-such-model@main@{ScriptedModelProvider.ProviderId}", messages });
        var (otherInstance, _, _) = await _fixture.ChatAsync(new { model = $"{ScriptedModelProvider.ChatModel}@nowhere@{ScriptedModelProvider.ProviderId}", messages });
        var (noMessages, _, _) = await _fixture.ChatAsync(new { model = OpenAIHost.ChatModel, messages = Array.Empty<object>() });
        var (badRole, _, _) = await _fixture.ChatAsync(new { model = OpenAIHost.ChatModel, messages = new[] { new { role = "narrator", content = "Hi" } } });
        var (badTool, _, _) = await _fixture.ChatAsync(new { model = OpenAIHost.ChatModel, messages, tools = new[] { new { type = "retrieval" } } });
        var (badCall, _, _) = await _fixture.ChatAsync(new { model = OpenAIHost.ChatModel, messages = new object[] { new { role = "assistant", tool_calls = new[] { new { id = "c" } } } } });
        var (badFormat, _, _) = await _fixture.ChatAsync(new { model = OpenAIHost.ChatModel, messages, response_format = new { type = "json_schema" } });
        var (choices, _, _) = await _fixture.ChatAsync(new { model = OpenAIHost.ChatModel, messages, n = 3 });
        var (embedding, _, _) = await _fixture.ChatAsync(new { model = OpenAIHost.EmbeddingModel, messages });

        ((int)failing).Should().BeGreaterThanOrEqualTo(500, failingBody);
        JsonDocument.Parse(failingBody).RootElement.GetProperty("error").GetProperty("code").GetString().Should().Be("model.unavailable");
        streamFailing.Should().Be(HttpStatusCode.OK);
        OpenAIHost.Chunks(streamBody, out var done).Any(chunk => chunk.TryGetProperty("error", out _)).Should().BeTrue(streamBody);
        done.Should().BeTrue();
        unknown.Should().Be(HttpStatusCode.NotFound);
        JsonDocument.Parse(unknownBody).RootElement.GetProperty("error").GetProperty("code").GetString().Should().Be("model_not_found");
        otherInstance.Should().Be(HttpStatusCode.NotFound);
        noMessages.Should().Be(HttpStatusCode.BadRequest);
        badRole.Should().Be(HttpStatusCode.BadRequest);
        badTool.Should().Be(HttpStatusCode.BadRequest);
        badCall.Should().Be(HttpStatusCode.BadRequest);
        badFormat.Should().Be(HttpStatusCode.BadRequest);
        choices.Should().Be(HttpStatusCode.BadRequest);
        embedding.Should().NotBe(HttpStatusCode.OK, "an embedding model does not chat");
    }

    private async Task<PrismRag.Abstractions.Operations.UsageRecord> MeteredAsync(string feature)
    {
        var until = TimeProvider.System.GetUtcNow().AddSeconds(30);
        while (true)
        {
            if (_fixture.Usage.Records.LastOrDefault(record => record.Source == feature) is { } found)
            {
                return found;
            }

            if (TimeProvider.System.GetUtcNow() > until)
            {
                throw new TimeoutException($"No call of {feature} was metered.");
            }

            await Task.Delay(50, Cancellation);
        }
    }
}

/// <summary><c>POST /openai/v1/embeddings</c> (FR-API-010).</summary>
[Trait("Category", "Component")]
[Collection(OpenAIDatabaseCollection.Name)]
public sealed class EmbeddingsEndpointTests(OpenAIHost fixture) : IClassFixture<OpenAIHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Texts__come_back_as_vectors_in_their_order__with_their_usage__as_floats_or_base64()
    {
        var (status, body) = await EmbedAsync(new { model = OpenAIHost.EmbeddingModel, input = new[] { "first text", "second text" } });
        var (_, single) = await EmbedAsync(new { model = OpenAIHost.EmbeddingModel, input = "first text", encoding_format = "base64" });
        var answer = JsonDocument.Parse(body).RootElement;
        var encoded = JsonDocument.Parse(single).RootElement.GetProperty("data")[0].GetProperty("embedding").GetString()!;

        status.Should().Be(HttpStatusCode.OK, body);
        answer.GetProperty("object").GetString().Should().Be("list");
        answer.GetProperty("model").GetString().Should().Be(OpenAIHost.EmbeddingModel);
        var data = answer.GetProperty("data").EnumerateArray().ToList();
        data.Select(item => item.GetProperty("index").GetInt32()).Should().Equal(0, 1);
        data.Should().OnlyContain(item => item.GetProperty("object").GetString() == "embedding" && item.GetProperty("embedding").GetArrayLength() == 64);
        data[0].GetProperty("embedding").ToString().Should().NotBe(data[1].GetProperty("embedding").ToString());
        answer.GetProperty("usage").GetProperty("prompt_tokens").GetInt64().Should().Be(answer.GetProperty("usage").GetProperty("total_tokens").GetInt64());
        var floats = new float[64];
        Buffer.BlockCopy(Convert.FromBase64String(encoded), 0, floats, 0, 64 * sizeof(float));
        floats.Should().Equal(data[0].GetProperty("embedding").EnumerateArray().Select(value => value.GetSingle()));
    }

    [Fact]
    public async Task A_key_without_chat_use__an_unknown_model__and_a_bad_input__are_refused_in_the_openai_shape()
    {
        using var owner = await fixture.OwnerAsync();
        var datasetsOnly = (await OpenAIHost.SendAsync(owner, HttpMethod.Post, "api/v1/api-keys", new { name = "datasets", scopes = new[] { "datasets:read" } })).GetProperty("secret").GetString();

        var (withoutScope, scopeBody) = await EmbedAsync(new { model = OpenAIHost.EmbeddingModel, input = "x" }, datasetsOnly);
        var (unknown, unknownBody) = await EmbedAsync(new { model = $"nothing@main@{ScriptedModelProvider.ProviderId}", input = "x" });
        var (assistant, _) = await EmbedAsync(new { model = $"assistant/{fixture.Assistant}", input = "x" });
        var (empty, _) = await EmbedAsync(new { model = OpenAIHost.EmbeddingModel, input = Array.Empty<string>() });
        var (tokens, _) = await EmbedAsync(new { model = OpenAIHost.EmbeddingModel, input = new[] { 1, 2, 3 } });
        var (blank, _) = await EmbedAsync(new { model = OpenAIHost.EmbeddingModel, input = "" });
        var (encoding, _) = await EmbedAsync(new { model = OpenAIHost.EmbeddingModel, input = "x", encoding_format = "int8" });
        var (missing, _) = await EmbedAsync(new { model = OpenAIHost.EmbeddingModel });
        var (notJson, _) = await EmbedAsync("not an object");

        withoutScope.Should().Be(HttpStatusCode.Forbidden, scopeBody);
        JsonDocument.Parse(scopeBody).RootElement.GetProperty("error").GetProperty("type").GetString().Should().Be("permission_error");
        unknown.Should().Be(HttpStatusCode.NotFound, unknownBody);
        JsonDocument.Parse(unknownBody).RootElement.GetProperty("error").GetProperty("code").GetString().Should().Be("model_not_found");
        assistant.Should().Be(HttpStatusCode.NotFound);
        empty.Should().Be(HttpStatusCode.BadRequest);
        tokens.Should().Be(HttpStatusCode.BadRequest);
        blank.Should().Be(HttpStatusCode.BadRequest);
        encoding.Should().Be(HttpStatusCode.BadRequest);
        missing.Should().Be(HttpStatusCode.BadRequest);
        notJson.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task An_embedding__is_metered_under_the_caller()
    {
        await EmbedAsync(new { model = OpenAIHost.EmbeddingModel, input = "metered text" });
        var until = TimeProvider.System.GetUtcNow().AddSeconds(30);
        while (fixture.Usage.Records.All(record => record.Source != EmbeddingsEndpoint.Feature) && TimeProvider.System.GetUtcNow() < until)
        {
            await Task.Delay(50, Cancellation);
        }

        fixture.Usage.Records.Last(record => record.Source == EmbeddingsEndpoint.Feature).User.Should().Be(fixture.Owner);
    }

    private async Task<(HttpStatusCode Status, string Body)> EmbedAsync(object request, string? key = null)
    {
        using var client = fixture.KeyClient(key);
        using var response = await client.PostAsJsonAsync(new Uri("openai/v1/embeddings", UriKind.Relative), request, Cancellation);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Cancellation));
    }
}
