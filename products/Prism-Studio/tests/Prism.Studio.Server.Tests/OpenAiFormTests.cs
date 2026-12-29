using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using OpenAI;
using OpenAI.Chat;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Following;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using StudioApp = Prism.Studio.Apps.Domain.App;

namespace Prism.Studio.Server.Tests;

/// <summary>What the OpenAI form's tests share: an app over a fake agent, the official client pointed at the test host, and the frames of a
/// stream.</summary>
internal static class OpenAiRig
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<StudioApp> AppAsync(ServerRig rig, string slug, FakeAgent agent, AppAccess access = AppAccess.Key, string? settings = null)
    {
        rig.Agents.AddAgent(agent);
        var app = StudioApp.Create(Guid.CreateVersion7(), ServerRig.Acme, Guid.CreateVersion7(), Guid.CreateVersion7(), DesignKind.Agent, slug, slug, AppKind.Api,
            Guid.CreateVersion7(), DateTimeOffset.UtcNow).Value;
        app.SetAccess(access, DateTimeOffset.UtcNow);
        app.PublishEntry(new AppEntry(ArtefactKind.Agent, agent.Name, agent.Version), DateTimeOffset.UtcNow);
        if (settings is not null)
        {
            app.Configure(JsonElement.Parse(settings), DateTimeOffset.UtcNow);
        }

        (await rig.App.Services.GetRequiredService<IAppStore>().AddAsync(app, Ct)).Should().BeTrue("the rig has no app {0}", slug);
        return app;
    }

    /// <summary>OpenAI's own client, with an address, a key and a model name: nothing else changed.</summary>
    public static ChatClient Client(ServerRig rig, string model, string key = ServerRig.Key) =>
        new(model, new ApiKeyCredential(key), new OpenAIClientOptions
        {
            Endpoint = new Uri(rig.Client.BaseAddress!, "/openai/v1"),
            Transport = new HttpClientPipelineTransport(rig.Client),
        });

    /// <summary>Follows a run to its end, as the apps role's follower does, which releases its session.</summary>
    public static async Task FollowAsync(ServerRig rig, StudioApp app, string run, Guid? session)
    {
        var services = rig.App.Services;
        var follower = new RunFollower(services.GetRequiredService<IAppStore>(), services.GetRequiredService<RunComponents>(), services.GetRequiredService<RunTurnWriter>());
        await follower.FollowAsync(new FollowedRun(ServerRig.Acme, new RunId(run), app.Id, session), Ct);
    }

    public static List<JsonElement> Chunks(string stream) =>
        [.. stream.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(f => f.Split('\n').FirstOrDefault(l => l.StartsWith("data: {", StringComparison.Ordinal)))
            .OfType<string>().Select(l => JsonElement.Parse(l[6..]))];

    public static async Task<(HttpResponseMessage Response, string Text)> PostAsync(ServerRig rig, string path, object body, string? key = ServerRig.Key)
    {
        var response = await rig.Client.SendAsync(rig.Request(HttpMethod.Post, path, key, body), Ct);
        return (response, await response.Content.ReadAsStringAsync(Ct));
    }
}

/// <summary>T9.5: the OpenAI form (L07, section 9) with OpenAI's own client library, pinned in this project: a completion of an app, whole and
/// streamed, whose <c>usage</c> is the run's; an unknown model and a refused field in OpenAI's error object; sampling fields ignored with a header
/// that says so; the earlier messages as the history of a run with no session, or <c>session</c> continuing one; <c>user</c> as the visitor; an
/// image part reaching the run as an attachment; the Responses shape; and a key the form does not take.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class OpenAiFormTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => OpenAiRig.Ct;

    private static FakeAgent Answering => new("support--answers", "v1") { Output = "Your refund was issued.", Deltas = ["Your refund ", "was issued."], InputTokens = 1840, OutputTokens = 212 };

    [Fact]
    public async Task The_official_client_completes_and_streams_a_chat_with_an_app_and_usage_is_the_runs()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await OpenAiRig.AppAsync(rig, "answers", Answering);
        var client = OpenAiRig.Client(rig, "app/answers");

        ChatCompletion completion = await client.CompleteChatAsync([new UserChatMessage("Where is my refund?")], cancellationToken: Ct);
        completion.Content.Should().ContainSingle().Which.Text.Should().Be("Your refund was issued.");
        completion.FinishReason.Should().Be(ChatFinishReason.Stop);
        completion.Model.Should().Be("app/answers");
        completion.Usage.InputTokenCount.Should().Be(1840);
        completion.Usage.OutputTokenCount.Should().Be(212);

        var text = new StringBuilder();
        ChatFinishReason? finish = null;
        ChatTokenUsage? usage = null;
        await foreach (var update in client.CompleteChatStreamingAsync([new UserChatMessage("Where is my refund?")], cancellationToken: Ct))
        {
            foreach (var part in update.ContentUpdate)
            {
                text.Append(part.Text);
            }

            if (update.FinishReason is { } reason)
            {
                finish = reason;
            }

            usage ??= update.Usage;
        }

        text.ToString().Should().Be("Your refund was issued.");
        finish.Should().Be(ChatFinishReason.Stop);
        usage!.InputTokenCount.Should().Be(1840);
        usage.OutputTokenCount.Should().Be(212);
    }

    [Fact]
    public async Task A_published_apps_live_version_answers_by_address_key_and_model_and_a_design_that_asks_a_person_is_warned()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var live = await LiveApp.CreateAsync(rig, versions: 2, live: 2);
        (await live.Ada.SendAsync(HttpMethod.Patch, LiveApp.App, new { access = "key" })).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        ChatCompletion completion = await OpenAiRig.Client(rig, "app/desk").CompleteChatAsync([new UserChatMessage("Hello")], cancellationToken: Ct);
        completion.Content.Single().Text.Should().Be("Answer 2.", "the app serves its live version");

        // An api app serves the design: a node that asks a person is a warning, since a caller of the OpenAI form cannot answer (CNV-511).
        var asking = new
        {
            schemaVersion = "2.0",
            kind = "agent",
            nodes = new object[]
            {
                new { id = "agent", type = "agent", config = new { instructions = "Refund orders.", model = "default" } },
                new { id = "refund", type = "tool", config = new { tool = "refund", approval = "always" } },
            },
            edges = new object[] { new { from = "refund", to = "agent" } },
        };
        var (judged, report) = await live.Ada.SendAsync(HttpMethod.Post, $"{live.Design}/draft:validate", new { document = asking });
        judged.StatusCode.Should().Be(HttpStatusCode.OK, report.ToString());
        report.GetProperty("findings").EnumerateArray().Should().ContainSingle(f => f.GetProperty("code").GetString() == "CNV-511")
            .Which.GetProperty("severity").GetString().Should().Be("warning");
    }

    [Fact]
    public async Task A_stream_is_chunks_of_the_deltas_then_the_last_with_stop_usage_and_the_run()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await OpenAiRig.AppAsync(rig, "answers", Answering);

        var (response, text) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new { model = "app/answers", stream = true, messages = new[] { new { role = "user", content = "Hi" } } });

        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        text.TrimEnd().Should().EndWith("data: [DONE]");
        var chunks = OpenAiRig.Chunks(text);
        chunks[0].GetProperty("choices")[0].GetProperty("delta").GetProperty("role").GetString().Should().Be("assistant");
        chunks.Where(c => c.GetProperty("choices").GetArrayLength() > 0 && c.GetProperty("choices")[0].GetProperty("delta").TryGetProperty("content", out _))
            .Select(c => c.GetProperty("choices")[0].GetProperty("delta").GetProperty("content").GetString()).Should().ContainInOrder("Your refund ", "was issued.");
        var last = chunks[^1];
        last.GetProperty("object").GetString().Should().Be("chat.completion.chunk");
        last.GetProperty("choices")[0].GetProperty("finish_reason").GetString().Should().Be("stop");
        last.GetProperty("usage").GetProperty("total_tokens").GetInt64().Should().Be(2052);
        last.GetProperty("prism.run").GetString().Should().NotBeNullOrEmpty();
        last.TryGetProperty("prism.session", out _).Should().BeFalse("a run with no session creates none");
    }

    [Fact]
    public async Task An_unknown_model_and_a_refused_field_are_openai_errors_with_studios_code()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await OpenAiRig.AppAsync(rig, "answers", Answering);
        var messages = new[] { new { role = "user", content = "Hi" } };

        foreach (var model in new[] { "gpt-5", "app/nothing", "app/plain" })
        {
            var (response, text) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new { model, messages });
            response.StatusCode.Should().Be(HttpStatusCode.NotFound, model);
            var error = JsonElement.Parse(text).GetProperty("error");
            error.GetProperty("code").GetString().Should().Be("model_not_found", "{0} is not an app this key may use", model);
            error.GetProperty("type").GetString().Should().Be("not_found_error");
            error.GetProperty("param").GetString().Should().Be("model");
        }

        var (Response, Text) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions",
            new { model = "app/answers", messages, tools = new[] { new { type = "function", function = new { name = "lookup" } } } });
        Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var invalid = JsonElement.Parse(Text).GetProperty("error");
        invalid.GetProperty("code").GetString().Should().Be("studio.validation");
        invalid.GetProperty("param").GetString().Should().Be("tools");
        invalid.GetProperty("type").GetString().Should().Be("invalid_request_error");
        (await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new { model = "app/answers", messages, tool_choice = "auto" })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var unknown = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new { model = "app/answers", messages, conversation_id = "x" });
        unknown.Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        JsonElement.Parse(unknown.Text).GetProperty("error").GetProperty("message").GetString().Should().Contain("session, include_reasoning, citations");

        var thrown = await FluentActions.Awaiting(() => OpenAiRig.Client(rig, "gpt-5").CompleteChatAsync([new UserChatMessage("Hi")], cancellationToken: Ct))
            .Should().ThrowAsync<ClientResultException>();
        thrown.Which.Status.Should().Be(404);
    }

    [Fact]
    public async Task Sampling_fields_are_ignored_with_a_header_and_system_messages_do_not_reach_the_app()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await OpenAiRig.AppAsync(rig, "answers", Answering);

        var (response, text) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new
        {
            model = "app/answers",
            temperature = 0.1,
            max_tokens = 5,
            messages = new object[] { new { role = "system", content = "Be brief." }, new { role = "user", content = "Hi" } },
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("X-Prism-Ignored-Fields").Single().Should().Be("temperature, max_tokens, system");
        var run = new RunId(JsonElement.Parse(text).GetProperty("prism.run").GetString()!);
        var start = rig.Agents.StartOf(ServerRig.Acme, run)!;
        start.Input.Should().ContainSingle().Which.Text.Should().Be("Hi");
    }

    [Fact]
    public async Task Earlier_messages_are_the_history_without_a_session_and_session_continues_one_of_the_visitors()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var app = await OpenAiRig.AppAsync(rig, "answers", Answering);

        var (_, text) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new
        {
            model = "app/answers",
            messages = new object[] { new { role = "user", content = "Order A-7" }, new { role = "assistant", content = "Noted." }, new { role = "user", content = "Where is it?" } },
        });
        var stateless = new RunId(JsonElement.Parse(text).GetProperty("prism.run").GetString()!);
        rig.Agents.StartOf(ServerRig.Acme, stateless)!.Input.Select(m => (m.Role.Value, m.Text)).Should().Equal(("user", "Order A-7"), ("assistant", "Noted."), ("user", "Where is it?"));
        var link = await rig.App.Services.GetRequiredService<IRunLinkStore>().GetAsync(ServerRig.Acme, stateless, Ct);
        link!.Session.Should().BeNull("no session is created");

        var (_, opened) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new { model = "app/answers", session = "new", user = "visitor-7", messages = new[] { new { role = "user", content = "Hi" } } });
        var session = JsonElement.Parse(opened).GetProperty("prism.session").GetString()!;
        var stored = await rig.App.Services.GetRequiredService<ISessionStore>().GetAsync(ServerRig.Acme, Guid.Parse(session), Ct);
        stored!.App.Should().Be(app.Id);
        stored.Party.Should().Be(new SessionParty.Visitor("visitor:visitor-7"));
        await OpenAiRig.FollowAsync(rig, app, JsonElement.Parse(opened).GetProperty("prism.run").GetString()!, Guid.Parse(session));

        var (again, continued) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new { model = "app/answers", session, user = "visitor-7", messages = new[] { new { role = "user", content = "And?" } } });
        again.StatusCode.Should().Be(HttpStatusCode.OK);
        JsonElement.Parse(continued).GetProperty("prism.session").GetString().Should().Be(session);
        var (other, refused) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new { model = "app/answers", session, user = "visitor-8", messages = new[] { new { role = "user", content = "Hi" } } });
        other.StatusCode.Should().Be(HttpStatusCode.NotFound, "a visitor's sessions are theirs alone");
        JsonElement.Parse(refused).GetProperty("error").GetProperty("code").GetString().Should().Be(StudioErrors.NotFound);
    }

    [Fact]
    public async Task An_image_part_reaches_the_run_as_an_attachment_and_an_address_is_not_fetched()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await OpenAiRig.AppAsync(rig, "answers", Answering);
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };

        var (response, text) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new
        {
            model = "app/answers",
            messages = new[]
            {
                new { role = "user", content = new object[] { new { type = "text", text = "What is this?" }, new { type = "image_url", image_url = new { url = "data:image/png;base64," + Convert.ToBase64String(png) } } } },
            },
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        var run = new RunId(JsonElement.Parse(text).GetProperty("prism.run").GetString()!);
        var message = rig.Agents.StartOf(ServerRig.Acme, run)!.Input.Single();
        message.Text.Should().Be("What is this?");
        var image = message.Contents.OfType<Microsoft.Extensions.AI.DataContent>().Single();
        image.MediaType.Should().Be("image/png");
        image.Data.ToArray().Should().Equal(png);

        var (remote, _) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new
        {
            model = "app/answers",
            messages = new[] { new { role = "user", content = new object[] { new { type = "image_url", image_url = new { url = "https://example.com/a.png" } } } } },
        });
        remote.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var (refused, _) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new
        {
            model = "app/answers",
            messages = new[] { new { role = "user", content = new object[] { new { type = "file", file = new { filename = "run.exe", file_data = Convert.ToBase64String(png) } } } } },
        });
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "the app's rules take no file of that type");
    }

    [Fact]
    public async Task A_response_has_the_message_item_and_usage_whole_and_streamed()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await OpenAiRig.AppAsync(rig, "answers", Answering);

        var (response, text) = await OpenAiRig.PostAsync(rig, "/openai/v1/responses", new { model = "app/answers", input = "Where is my refund?", instructions = "Be brief." });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("X-Prism-Ignored-Fields").Single().Should().Be("instructions");
        var whole = JsonElement.Parse(text);
        whole.GetProperty("object").GetString().Should().Be("response");
        whole.GetProperty("status").GetString().Should().Be("completed");
        var item = whole.GetProperty("output").EnumerateArray().Single();
        item.GetProperty("type").GetString().Should().Be("message");
        item.GetProperty("content")[0].GetProperty("text").GetString().Should().Be("Your refund was issued.");
        whole.GetProperty("usage").GetProperty("input_tokens").GetInt64().Should().Be(1840);

        var (_, stream) = await OpenAiRig.PostAsync(rig, "/openai/v1/responses", new { model = "app/answers", input = new[] { new { role = "user", content = "Where?" } }, stream = true });
        var events = OpenAiRig.Chunks(stream);
        events.Select(e => e.GetProperty("type").GetString()).Should().StartWith(["response.created", "response.in_progress", "response.output_item.added", "response.content_part.added", "response.output_text.delta"])
            .And.EndWith(["response.output_text.done", "response.content_part.done", "response.output_item.done", "response.completed"]);
        events.Select(e => e.GetProperty("sequence_number").GetInt32()).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        events[^1].GetProperty("response").GetProperty("usage").GetProperty("output_tokens").GetInt64().Should().Be(212);

        (await OpenAiRig.PostAsync(rig, "/openai/v1/responses", new { model = "app/answers", input = "x", tools = new[] { new { type = "function", name = "f" } } })).Response.StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
        (await OpenAiRig.PostAsync(rig, "/openai/v1/responses", new { model = "app/answers", input = "x", previous_response_id = "resp_1" })).Response.StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task No_key_an_embed_token_and_a_member_session_are_refused_in_openai_shape()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var body = new { model = "app/keyed", messages = new[] { new { role = "user", content = "Hi" } } };

        var (none, text) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", body, key: null);
        none.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var error = JsonElement.Parse(text).GetProperty("error");
        error.GetProperty("type").GetString().Should().Be("authentication_error");
        error.GetProperty("code").GetString().Should().Be(StudioErrors.AuthRequired);

        var plain = await rig.AppIdAsync("plain");
        var (_, token) = await rig.SendAsync(HttpMethod.Post, "embed-tokens", ServerRig.Builder, new { app = plain, name = "shop", origins = new[] { "https://shop.example" } });
        var request = rig.Request(HttpMethod.Post, "/openai/v1/chat/completions", token.GetProperty("value").GetString(), body);
        request.Headers.Add("Origin", "https://shop.example");
        (await rig.Client.SendAsync(request, Ct)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "an embed token opens the embedded page, not the OpenAI form");
        (await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", body, "psk_000000000000_" + new string('a', 43))).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", body, ServerRig.OtherKey)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "a key of another workspace finds no app here");
    }
}

/// <summary>T9.5: a run that parks (L07, section 9) ends the answer with <c>prism.pending</c>, whole or streamed, with <c>finish_reason: "stop"</c>,
/// never <c>requires_action</c>; and the request is answered through the run's routes with the same key, after which the run completes.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class OpenAiPendingTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => OpenAiRig.Ct;

    [Fact]
    public async Task A_run_that_parks_ends_with_prism_pending_and_is_answered_through_the_runs_routes()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await OpenAiRig.AppAsync(rig, "intake", new FakeAgent("support--intake", "v1") { Question = "Which order?", Output = "Found it." });

        var (response, text) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new { model = "app/intake", messages = new[] { new { role = "user", content = "Where is my parcel?" } } });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var completion = JsonElement.Parse(text);
        completion.GetProperty("choices")[0].GetProperty("finish_reason").GetString().Should().Be("stop");
        completion.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString().Should().Be("Which order?", "the question is what the app said");
        var pending = completion.GetProperty("prism.pending");
        pending.GetProperty("kind").GetString().Should().Be("input");
        pending.GetProperty("question").GetString().Should().Be("Which order?");
        var run = pending.GetProperty("runId").GetString()!;
        pending.GetProperty("answer").GetString().Should().StartWith($"/api/v1/workspaces/acme/runs/{Uri.EscapeDataString(run)}/inputs/");

        var (answered, _) = await rig.SendAsync(HttpMethod.Post, pending.GetProperty("answer").GetString()!, ServerRig.Key, new { values = new { order = "A-7" } });
        answered.StatusCode.Should().Be(HttpStatusCode.OK);
        var (_, state) = await rig.SendAsync(HttpMethod.Get, $"runs/{Uri.EscapeDataString(run)}", ServerRig.Key);
        state.GetProperty("status").GetString().Should().Be("completed");
    }

    [Fact]
    public async Task A_streamed_run_that_waits_for_an_approval_ends_its_last_chunk_with_prism_pending()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await OpenAiRig.AppAsync(rig, "payouts", new FakeAgent("support--refunds-api", "v1") { ApprovalAssignees = ["group:finance"], Output = "Refunded." });

        var (_, text) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new { model = "app/payouts", stream = true, messages = new[] { new { role = "user", content = "Refund A-7" } } });

        text.TrimEnd().Should().EndWith("data: [DONE]");
        var last = OpenAiRig.Chunks(text)[^1];
        last.GetProperty("choices")[0].GetProperty("finish_reason").GetString().Should().Be("stop");
        var pending = last.GetProperty("prism.pending");
        pending.GetProperty("kind").GetString().Should().Be("approval");
        pending.GetProperty("inboxId").GetString().Should().StartWith("ag:");
        pending.TryGetProperty("answer", out _).Should().BeFalse("an approval is decided by its assignees in the inbox");

        var (_, response) = await OpenAiRig.PostAsync(rig, "/openai/v1/responses", new { model = "app/payouts", input = "Refund A-8" });
        var whole = JsonElement.Parse(response);
        whole.GetProperty("status").GetString().Should().Be("incomplete");
        whole.GetProperty("prism.pending").GetProperty("kind").GetString().Should().Be("approval");
    }
}

/// <summary>T9.5: <c>GET /openai/v1/models</c> (L07, section 9) lists, as <c>app/&lt;slug&gt;</c>, the apps a key may use: those open to keys and
/// those its scope names; one model is read by name; a key's workspace is found by the key alone.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class OpenAiModelsTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_key_sees_only_the_apps_its_scope_names_and_those_open_to_keys()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var plain = await rig.AppIdAsync("plain");
        var (_, scoped) = await rig.SendAsync(HttpMethod.Post, "keys", ServerRig.Admin, new { name = "scoped", apps = new[] { plain } });
        var (_, unscoped) = await rig.SendAsync(HttpMethod.Post, "keys", ServerRig.Admin, new { name = "unscoped" });

        (await ModelsAsync(rig, scoped.GetProperty("value").GetString()!)).Should().BeEquivalentTo("app/keyed", "app/plain");
        (await ModelsAsync(rig, unscoped.GetProperty("value").GetString()!)).Should().BeEquivalentTo("app/keyed");

        var (one, model) = await rig.SendAsync(HttpMethod.Get, "/openai/v1/models/app/plain", scoped.GetProperty("value").GetString());
        one.StatusCode.Should().Be(HttpStatusCode.OK);
        model.GetProperty("object").GetString().Should().Be("model");
        model.GetProperty("owned_by").GetString().Should().Be("acme");
        var (none, error) = await rig.SendAsync(HttpMethod.Get, "/openai/v1/models/app/plain", unscoped.GetProperty("value").GetString());
        none.StatusCode.Should().Be(HttpStatusCode.NotFound);
        error.GetProperty("error").GetProperty("code").GetString().Should().Be("model_not_found");

        // A key of the database names its workspace by its prefix: the completion runs in acme.
        var (answered, text) = await OpenAiRig.PostAsync(rig, "/openai/v1/chat/completions", new { model = "app/plain", messages = new[] { new { role = "user", content = "Hi" } } },
            scoped.GetProperty("value").GetString());
        answered.StatusCode.Should().Be(HttpStatusCode.OK, text);
        JsonElement.Parse(text).GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString().Should().Be("It shipped.");

        var id = scoped.GetProperty("credential").GetProperty("id").GetString();
        (await rig.SendAsync(HttpMethod.Delete, $"keys/{id}", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var (revoked, refusal) = await rig.SendAsync(HttpMethod.Get, "/openai/v1/models", scoped.GetProperty("value").GetString());
        revoked.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        refusal.GetProperty("error").GetProperty("type").GetString().Should().Be("authentication_error");
    }

    private static async Task<List<string>> ModelsAsync(ServerRig rig, string key)
    {
        var (response, body) = await rig.SendAsync(HttpMethod.Get, "/openai/v1/models", key);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.GetProperty("object").GetString().Should().Be("list");
        return [.. body.GetProperty("data").EnumerateArray().Select(m => m.GetProperty("id").GetString()!)];
    }
}
