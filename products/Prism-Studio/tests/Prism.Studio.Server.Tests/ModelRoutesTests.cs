using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql.Security;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>The rig of T8.1: Studio's server with a model plane in memory that stands for Prism Gateway.</summary>
internal static class ModelRig
{
    public static readonly Principal Operator = new Principal(ServerRig.Acme, "system:operator", PrincipalKind.System).WithPermissions(["gateway.settings.read", "gateway.settings.write"]);

    public static async Task<(ServerRig Rig, FakeModelPlane Models)> CreateAsync(PostgreSqlFixture postgres)
    {
        var models = new FakeModelPlane()
            .AddModel(new ModelInfo("acme-ai/fast", "Chat") { Capabilities = ["Streaming", "Tools"], ContextWindow = 128_000 }, pricePerThousandTokens: 0.002m)
            .AddModel(new ModelInfo("acme-ai/smart", "Chat") { Capabilities = ["Streaming", "Tools", "Reasoning"] }, pricePerThousandTokens: 0.01m)
            .AddModel(new ModelInfo("acme-ai/unpriced", "Chat"))
            .AddModel(new ModelInfo("acme-ai/embed", "Embedding") { EmbeddingDimensions = 1024 }, pricePerThousandTokens: 0.0001m);
        var rig = await ServerRig.CreateAsync(postgres, configure: s => s.AddSingleton<IModelPlane>(models));
        return (rig, models);
    }

    public static string Problem(JsonElement body) => body.GetProperty("code").GetString()!;
}

/// <summary>T8.1: the model settings are Prism Gateway's, edited whole against their version; a credential goes to the secret store and is never
/// read back; a connection's check reports the provider's answer.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ModelSettingsRoutesTests(PostgreSqlFixture postgres)
{
    private const string Marker = "sk-t81-credential-marker-5521";

    private static object Settings(int version, string? credential = Marker) => new
    {
        version,
        connections = new[] { new { name = "acme-ai", provider = "openai-compatible", endpoint = "https://models.example.com/v1", credential } },
        defaults = new Dictionary<string, string> { ["chat"] = "acme-ai/fast" },
        routes = new[] { new { name = "assistants", models = new[] { "acme-ai/smart", "acme-ai/fast" } } },
    };

    [Fact]
    public async Task An_edit_with_a_stale_version_is_refused()
    {
        var (rig, models) = await ModelRig.CreateAsync(postgres);
        await using var _ = rig;

        var (read, empty) = await rig.SendAsync(HttpMethod.Get, "models/settings", ServerRig.Admin);
        read.StatusCode.Should().Be(HttpStatusCode.OK);
        empty.GetProperty("version").GetInt32().Should().Be(0);
        read.Headers.ETag!.Tag.Should().Be("\"0\"");

        var (saved, view) = await rig.SendAsync(HttpMethod.Put, "models/settings", ServerRig.Admin, Settings(0));
        saved.StatusCode.Should().Be(HttpStatusCode.OK);
        view.GetProperty("version").GetInt32().Should().Be(1);
        saved.Headers.ETag!.Tag.Should().Be("\"1\"");

        var (stale, problem) = await rig.SendAsync(HttpMethod.Put, "models/settings", ServerRig.Admin, Settings(0, credential: "sk-other-value-1234"));
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        ModelRig.Problem(problem).Should().Be(StudioErrors.PlaneVersionConflict);

        // The entity tag wins over the body's version.
        var tagged = rig.Request(HttpMethod.Put, "models/settings", ServerRig.Admin, Settings(1, credential: null));
        tagged.Headers.TryAddWithoutValidation("If-Match", "\"0\"");
        (await rig.Client.SendAsync(tagged, TestContext.Current.CancellationToken)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await models.GetSettingsAsync(ModelRig.Operator, TestContext.Current.CancellationToken))!.Version.Should().Be(1, "a refused edit writes nothing");
        (await rig.App.Services.GetRequiredService<ProtectedSecretStore>().ReadAsync(ServerRig.Acme, "model-acme-ai", TestContext.Current.CancellationToken))
            .Should().Be(Marker, "a stale screen does not replace the credential the settings use");
    }

    [Fact]
    public async Task A_credential_is_in_the_secret_store_and_not_in_the_settings_response()
    {
        var (rig, models) = await ModelRig.CreateAsync(postgres);
        await using var _ = rig;
        var ct = TestContext.Current.CancellationToken;

        var put = await rig.Client.SendAsync(rig.Request(HttpMethod.Put, "models/settings", ServerRig.Admin, Settings(0)), ct);
        put.StatusCode.Should().Be(HttpStatusCode.OK);
        (await put.Content.ReadAsStringAsync(ct)).Should().NotContain(Marker);
        var get = await rig.Client.SendAsync(rig.Request(HttpMethod.Get, "models/settings", ServerRig.Admin), ct);
        var text = await get.Content.ReadAsStringAsync(ct);
        text.Should().NotContain(Marker);
        var connection = JsonElement.Parse(text).GetProperty("connections")[0];
        connection.GetProperty("credentialSet").GetBoolean().Should().BeTrue();
        connection.GetProperty("secret").GetString().Should().Be("model-acme-ai");

        (await rig.App.Services.GetRequiredService<ProtectedSecretStore>().ReadAsync(ServerRig.Acme, "model-acme-ai", ct)).Should().Be(Marker);
        var gateway = (await models.GetSettingsAsync(ModelRig.Operator, ct))!.Value;
        gateway.Connections["acme-ai"].Secret.Should().Be("studio/acme/model-acme-ai", "the settings name the secret; the gateway reads it through the host's provider");
        gateway.Routes["assistants"].Should().Equal("acme-ai/smart", "acme-ai/fast");
        JsonSerializer.Serialize(gateway).Should().NotContain(Marker);

        // Saving again without a credential keeps the one that is set.
        var (again, view) = await rig.SendAsync(HttpMethod.Put, "models/settings", ServerRig.Admin, Settings(1, credential: null));
        again.StatusCode.Should().Be(HttpStatusCode.OK);
        view.GetProperty("connections")[0].GetProperty("credentialSet").GetBoolean().Should().BeTrue();

        var records = await rig.Agents.QueryAuditAsync(new Principal(ServerRig.Acme, "user:ada", PrincipalKind.User).WithPermissions(["audit.read"]), new AuditQuery { Limit = 100 }, ct);
        var changes = records.Records.Where(r => r.Entry.Action == "studio.model_settings.changed").Select(r => r.Entry).ToList();
        changes.Should().HaveCount(2);
        changes.Should().ContainSingle(e => e.Details.ContainsKey("secrets") && e.Details["secrets"] == "model-acme-ai");
        JsonSerializer.Serialize(records).Should().NotContain(Marker, "a record names a secret, never its value");
    }

    [Fact]
    public async Task A_connection_check_reports_the_providers_answer_without_the_key()
    {
        var (rig, models) = await ModelRig.CreateAsync(postgres);
        await using var _ = rig;
        await rig.SendAsync(HttpMethod.Put, "models/settings", ServerRig.Admin, Settings(0));
        models.ConnectionChecks = name => new ConnectionCheckResult(name, Reachable: true, Authenticated: false)
        {
            ErrorCode = "model.authentication",
            Detail = "The provider refused the credential (401 Unauthorized).",
            Duration = TimeSpan.FromMilliseconds(182),
        };

        var response = await rig.Client.SendAsync(rig.Request(HttpMethod.Post, "models/connections/acme-ai:check", ServerRig.Admin, new { }), TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        text.Should().NotContain(Marker);
        var check = JsonElement.Parse(text);
        check.GetProperty("ok").GetBoolean().Should().BeFalse();
        check.GetProperty("reachable").GetBoolean().Should().BeTrue();
        check.GetProperty("errorCode").GetString().Should().Be("model.authentication");
        check.GetProperty("message").GetString().Should().Contain("401");
        check.GetProperty("latencyMs").GetInt64().Should().Be(182);

        (await rig.SendAsync(HttpMethod.Post, "models/connections/acme-ai:check", ServerRig.Builder, new { })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Only_an_administrator_changes_the_settings_and_values_are_checked()
    {
        var (rig, _) = await ModelRig.CreateAsync(postgres);
        await using var __ = rig;

        (await rig.SendAsync(HttpMethod.Put, "models/settings", ServerRig.Builder, Settings(0))).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Get, "models/settings", ServerRig.Viewer)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (bad, problem) = await rig.SendAsync(HttpMethod.Put, "models/settings", ServerRig.Admin, new
        {
            version = 0,
            connections = new[] { new { name = "Acme AI", endpoint = "ftp://x" } },
            defaults = new Dictionary<string, string> { ["chat"] = "fast" },
        });
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        problem.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("field").GetString()).Should()
            .Contain(["connections[0].name", "connections[0].endpoint", "defaults.chat"]);
        (await rig.SendAsync(HttpMethod.Put, "models/settings", ServerRig.Admin, new { connections = Array.Empty<object>() })).Response.StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "a change names the version it was made against");
    }

    [Fact]
    public async Task The_catalogue_shows_kind_capabilities_and_price_and_a_bad_target_is_refused()
    {
        var (rig, _) = await ModelRig.CreateAsync(postgres);
        await using var __ = rig;
        await rig.SendAsync(HttpMethod.Put, "models/settings", ServerRig.Admin, Settings(0));

        var (listed, page) = await rig.SendAsync(HttpMethod.Get, "models/catalogue", ServerRig.Builder);
        listed.StatusCode.Should().Be(HttpStatusCode.OK);
        var items = page.GetProperty("items").EnumerateArray().ToDictionary(m => m.GetProperty("id").GetString()!);
        items.Keys.Should().BeEquivalentTo(["acme-ai/embed", "acme-ai/fast", "acme-ai/smart", "acme-ai/unpriced"]);
        items["acme-ai/fast"].GetProperty("kind").GetString().Should().Be("Chat");
        items["acme-ai/fast"].GetProperty("connection").GetString().Should().Be("acme-ai");
        items["acme-ai/fast"].GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).Should().Contain("Tools");
        items["acme-ai/fast"].GetProperty("price").GetProperty("inputPerMillion").GetDecimal().Should().Be(2m);
        items["acme-ai/fast"].GetProperty("typicalCall").GetProperty("cost").GetDecimal().Should().Be(0.003m);
        Absent(items["acme-ai/unpriced"], "price").Should().BeTrue("an unknown price is null, never zero");
        Absent(items["acme-ai/unpriced"], "typicalCall").Should().BeTrue();

        var (embeddings, onlyEmbeddings) = await rig.SendAsync(HttpMethod.Get, "models/catalogue?kind=embedding", ServerRig.Builder);
        embeddings.StatusCode.Should().Be(HttpStatusCode.OK);
        onlyEmbeddings.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("id").GetString()).Should().Equal("acme-ai/embed");

        var (resolved, route) = await rig.SendAsync(HttpMethod.Get, "models/catalogue?target=route:assistants", ServerRig.Builder);
        resolved.StatusCode.Should().Be(HttpStatusCode.OK);
        route.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("id").GetString()).Should().Equal("acme-ai/smart", "acme-ai/fast");

        var (bad, problem) = await rig.SendAsync(HttpMethod.Get, "models/catalogue?target=fast", ServerRig.Builder);
        bad.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        ModelRig.Problem(problem).Should().Be(StudioErrors.ModelBadTarget);
        (await rig.SendAsync(HttpMethod.Get, "models/catalogue?target=route:nowhere", ServerRig.Builder)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var (targets, list) = await rig.SendAsync(HttpMethod.Get, "models/routes", ServerRig.Viewer);
        targets.StatusCode.Should().Be(HttpStatusCode.OK);
        list.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("id").GetString()).Should().Equal("route:assistants", "default:chat");
        list.GetProperty("items")[0].GetProperty("models").EnumerateArray().Select(m => m.GetString()).Should().Equal("acme-ai/smart", "acme-ai/fast");
        (await rig.SendAsync(HttpMethod.Get, "models/routes", ServerRig.Key)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // A null is left out of an answer.
    private static bool Absent(JsonElement item, string property) => !item.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null;
}

/// <summary>T8.1: a workspace's quotas for tokens and cost, set by its administrator within the operator's (STU-OPS-2).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class QuotaTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_workspace_quota_above_the_operators_is_refused()
    {
        var (rig, models) = await ModelRig.CreateAsync(postgres);
        await using var _ = rig;
        var ct = TestContext.Current.CancellationToken;
        await models.UpdateQuotasAsync(ModelRig.Operator, new ModelQuotas { TokensPerDay = 100_000, CostPerMonth = 50m }, ct);

        var (refused, problem) = await rig.SendAsync(HttpMethod.Put, "models/quotas", ServerRig.Admin, new { tokensPerDay = 200_000 });
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        ModelRig.Problem(problem).Should().Be(StudioErrors.PolicyExceedsDeployment);
        problem.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("tokensPerDay");
        (await models.GetSettingsAsync(ModelRig.Operator, ct)).Should().BeNull("nothing was written");

        var (set, view) = await rig.SendAsync(HttpMethod.Put, "models/quotas", ServerRig.Admin, new { tokensPerDay = 40_000, costPerDay = 5m });
        set.StatusCode.Should().Be(HttpStatusCode.OK);
        view.GetProperty("workspace").GetProperty("tokensPerDay").GetInt64().Should().Be(40_000);
        var lines = view.GetProperty("lines").EnumerateArray().ToDictionary(l => l.GetProperty("name").GetString()!);
        lines["TokensPerDay"].GetProperty("limit").GetDecimal().Should().Be(40_000m, "the lower of the operator's and the workspace's");
        lines["TokensPerDay"].GetProperty("operator").GetDecimal().Should().Be(100_000m);
        lines["CostPerDay"].GetProperty("limit").GetDecimal().Should().Be(5m, "a cap where the operator set none");
        lines["CostPerMonth"].GetProperty("limit").GetDecimal().Should().Be(50m);
        (await models.GetSettingsAsync(ModelRig.Operator, ct))!.Value.Quotas!.TokensPerDay.Should().Be(40_000, "the cap is one field of the gateway's settings");

        // The gateway holds the same rule: a cap written to it directly above the assignment is refused there too.
        var current = (await models.GetSettingsAsync(ModelRig.Operator, ct))!;
        var direct = () => models.UpdateSettingsAsync(ModelRig.Operator, current.Value with { Quotas = new ModelQuotaLimits { CostPerMonth = 80m } }, current.Version, ct).AsTask();
        (await direct.Should().ThrowAsync<PlaneException>()).Which.Error.Code.Should().Be(StudioErrors.PolicyExceedsDeployment);

        var (settings, whole) = await rig.SendAsync(HttpMethod.Get, "models/settings", ServerRig.Admin);
        settings.StatusCode.Should().Be(HttpStatusCode.OK);
        whole.GetProperty("quotas").EnumerateArray().Select(q => q.GetProperty("name").GetString()).Should().Contain(["TokensPerDay", "CostPerDay", "CostPerMonth"]);

        (await rig.SendAsync(HttpMethod.Put, "models/quotas", ServerRig.Builder, new { tokensPerDay = 10 })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Put, "models/quotas", ServerRig.Admin, new { tokensPerDay = -1 })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}

/// <summary>T8.1: the playground sends one prompt to up to four models at once, each streamed on its own channel with its tokens, cost and time.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class PlaygroundTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task Four_targets_stream_side_by_side_and_one_that_fails_does_not_stop_the_others()
    {
        var (rig, models) = await ModelRig.CreateAsync(postgres);
        await using var _ = rig;

        // The three that answer each wait until all three have started: run one after the other, they would never finish.
        var together = new Gate(3);
        models.ChatClients = target => target switch
        {
            "acme-ai/broken" => throw new PlaneException(new Error("model.unavailable", "The model did not answer.", ErrorKind.Unavailable) { Retryable = true }),
            _ => new Streaming($"Answer from {target}.", together),
        };

        var events = await PlayAsync(rig, new { targets = new[] { "acme-ai/fast", "acme-ai/smart", "acme-ai/unpriced", "acme-ai/broken" }, prompt = "Say hello." });
        var byChannel = events.GroupBy(e => e.Data.GetProperty("channel").GetInt32()).ToDictionary(g => g.Key, g => g.ToList());
        byChannel.Keys.Should().BeEquivalentTo([0, 1, 2, 3]);
        foreach (var channel in new[] { 0, 1, 2 })
        {
            var stream = byChannel[channel];
            stream.Select(e => e.Type).Should().StartWith("run.started").And.EndWith("run.completed");
            stream.Single(e => e.Type == "message.completed").Data.GetProperty("text").GetString().Should().StartWith("Answer from acme-ai/");
            string.Concat(stream.Where(e => e.Type == "content.delta").Select(e => e.Data.GetProperty("text").GetString())).Should()
                .Be(stream.Single(e => e.Type == "message.completed").Data.GetProperty("text").GetString());
            var usage = stream.Single(e => e.Type == "usage").Data;
            usage.GetProperty("inputTokens").GetInt64().Should().Be(12);
            usage.GetProperty("outputTokens").GetInt64().Should().Be(30);
            stream.Single(e => e.Type == "run.completed").Data.GetProperty("durationMs").GetInt64().Should().BeGreaterThanOrEqualTo(0);
        }

        byChannel[0].Single(e => e.Type == "usage").Data.GetProperty("cost").GetDecimal().Should().Be(0.002m * 42 / 1000);
        byChannel[2].Single(e => e.Type == "usage").Data.GetProperty("cost").ValueKind.Should().Be(JsonValueKind.Null, "an unknown price is null, never zero");
        var failed = byChannel[3].Single(e => e.Type == "run.failed").Data;
        failed.GetProperty("code").GetString().Should().Be("model.unavailable");
        failed.GetProperty("retryable").GetBoolean().Should().BeTrue();
        byChannel[3].Should().NotContain(e => e.Type == "run.completed");

        // The deltas of the channels are interleaved in the one stream: they ran at once.
        var order = events.Where(e => e.Type == "content.delta").Select(e => e.Data.GetProperty("channel").GetInt32()).ToList();
        order.Zip(order.Skip(1)).Should().Contain(pair => pair.First != pair.Second);

        models.ChatRequests.Should().HaveCount(4).And.OnlyContain(r => r.Feature == "studio.playground" && r.Tags.UserId == "user:ana");
    }

    [Fact]
    public async Task One_model_answers_on_channel_zero_and_requests_are_checked_before_the_stream()
    {
        var (rig, models) = await ModelRig.CreateAsync(postgres);
        await using var _ = rig;
        models.ChatClients = target => new Streaming("Hello.", null);

        var events = await PlayAsync(rig, new { model = "acme-ai/fast", messages = new[] { new { role = "user", content = "Hi" } } });
        events.Select(e => e.Type).Should().Equal("run.started", "content.delta", "message.completed", "usage", "run.completed");
        events.Should().OnlyContain(e => e.Data.GetProperty("channel").GetInt32() == 0);

        var (bad, problem) = await rig.SendAsync(HttpMethod.Post, "playground/completions", ServerRig.Builder, new { targets = new[] { "acme-ai/fast", "fast" }, prompt = "Hi" });
        bad.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        ModelRig.Problem(problem).Should().Be(StudioErrors.ModelBadTarget);
        (await rig.SendAsync(HttpMethod.Post, "playground/completions", ServerRig.Builder, new { targets = new[] { "a/1", "a/2", "a/3", "a/4", "a/5" }, prompt = "Hi" }))
            .Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await rig.SendAsync(HttpMethod.Post, "playground/completions", ServerRig.Builder, new { model = "acme-ai/fast" })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await rig.SendAsync(HttpMethod.Post, "playground/completions", ServerRig.Viewer, new { model = "acme-ai/fast", prompt = "Hi" })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static async Task<List<(string Type, JsonElement Data)>> PlayAsync(ServerRig rig, object body)
    {
        var request = rig.Request(HttpMethod.Post, "playground/completions", ServerRig.Builder, body);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var response = await rig.Client.SendAsync(request, timeout.Token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        var text = await response.Content.ReadAsStringAsync(timeout.Token);
        return [.. text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(frame =>
        {
            var lines = frame.Split('\n');
            return (lines.Single(l => l.StartsWith("event: ", StringComparison.Ordinal))[7..], JsonElement.Parse(lines.Single(l => l.StartsWith("data: ", StringComparison.Ordinal))[6..]));
        })];
    }

    /// <summary>Lets its callers through once the given number have arrived.</summary>
    private sealed class Gate(int count)
    {
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public Task ArriveAsync()
        {
            if (Interlocked.Increment(ref _arrived) >= count)
            {
                _open.TrySetResult();
            }

            return _open.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    /// <summary>A model that streams its answer word by word, then its usage: 12 tokens in, 30 out.</summary>
    private sealed class Streaming(string answer, Gate? gate) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (gate is not null)
            {
                await gate.ArriveAsync();
            }

            foreach (var word in answer.Split(' ').Select((w, i) => i == 0 ? w : " " + w))
            {
                await Task.Delay(gate is null ? 0 : 20, cancellationToken);
                yield return new ChatResponseUpdate(ChatRole.Assistant, word);
            }

            yield return new ChatResponseUpdate { Contents = [new UsageContent(new UsageDetails { InputTokenCount = 12, OutputTokenCount = 30 })] };
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
