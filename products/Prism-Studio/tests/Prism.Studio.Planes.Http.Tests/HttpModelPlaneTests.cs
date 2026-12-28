using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using static Prism.Studio.Planes.Http.Tests.Rig;

namespace Prism.Studio.Planes.Http.Tests;

/// <summary>T12.3: the model plane over Prism Gateway's routes, in the gateway's wire forms (its management routes and <c>/v1</c>).</summary>
public sealed class HttpModelPlaneTests
{
    private const string Settings = """
        {"version":3,"changed_by":"x","settings":{
          "connections":{"openai":{"provider":"openai","endpoint":"https://api.example/","settings":{"region":"eu"},"credential":{"name":"openai-key"},"allow_insecure_transport":false,"future":1}},
          "permitted_connections":["openai"],"permitted_models":null,
          "routes":{"fast":["openai/mini","openai/big"]},
          "defaults":{"Chat":"openai/mini"},
          "rate_limits":{"openai":{"requests_per_minute":60,"tokens_per_minute":null}},
          "quotas":{"tokens_per_day":500},
          "capture_content":true,"retention_days":30,"unmirrored":"kept"}}
        """;

    private const string Models = """{"object":"list","data":[{"id":"openai/mini","owned_by":"openai"},{"id":"openai/big","owned_by":"openai"},{"id":"cheap","owned_by":"alias"}]}""";

    private static (HttpModelPlane Plane, RecordedComponent Component) Make(Func<Received, HttpResponseMessage> answer)
    {
        var component = new RecordedComponent(answer);
        return (new HttpModelPlane(Transport(Components.Gateway, component)), component);
    }

    private static HttpResponseMessage Gateway(Received r) => (r.Method.Method, r.PathAndQuery.Split('?')[0]) switch
    {
        ("GET", "/manage/tenants/acme/settings") => RecordedComponent.Json(Settings),
        ("PUT", "/manage/tenants/acme/settings") => RecordedComponent.Json("""{"version":4}"""),
        ("GET", "/v1/models") => RecordedComponent.Json(Models),
        _ => RecordedComponent.Status(HttpStatusCode.NotFound),
    };

    [Fact]
    public async Task Settings_are_read_in_Studios_terms()
    {
        var (plane, _) = Make(Gateway);
        var read = await plane.GetSettingsAsync(Ana, Ct);
        read!.Version.Should().Be(3);
        var settings = read.Value;
        settings.Connections["openai"].Secret.Should().Be("openai-key");
        settings.Connections["openai"].Settings["region"].Should().Be("eu");
        settings.Connections["openai"].Endpoint.Should().Be(new Uri("https://api.example/"));
        settings.PermittedConnections.Should().Equal("openai");
        settings.PermittedModels.Should().BeNull();
        settings.Routes["fast"].Should().Equal("openai/mini", "openai/big");
        settings.Defaults["chat"].Should().Be("openai/mini");
        settings.RateLimits["openai"].RequestsPerMinute.Should().Be(60);
        settings.Quotas!.TokensPerDay.Should().Be(500);
        settings.CaptureContent.Should().BeTrue();
        settings.RetentionDays.Should().Be(30);
    }

    [Fact]
    public async Task Absent_settings_are_null()
    {
        var (plane, _) = Make(_ => RecordedComponent.Status(HttpStatusCode.NotFound));
        (await plane.GetSettingsAsync(Ana, Ct)).Should().BeNull();
    }

    [Fact]
    public async Task A_write_sends_the_whole_document_with_the_expected_version_and_keeps_what_Studio_does_not_mirror()
    {
        var (plane, component) = Make(Gateway);
        var current = (await plane.GetSettingsAsync(Ana, Ct))!.Value;
        var written = await plane.UpdateSettingsAsync(Ana, current with { CaptureContent = false, Defaults = new Dictionary<string, string> { ["embedding"] = "openai/big" } }, 3, Ct);
        written.Version.Should().Be(4);
        var put = component.Requests.Last(r => r.Method == HttpMethod.Put);
        put.Headers["If-Match"].Should().Be("\"3\"");
        var body = JsonNode.Parse(put.Body!)!;
        body["unmirrored"]!.GetValue<string>().Should().Be("kept");
        body["connections"]!["openai"]!["future"]!.GetValue<int>().Should().Be(1);
        body["capture_content"]!.GetValue<bool>().Should().BeFalse();
        body["defaults"]!["Embedding"]!.GetValue<string>().Should().Be("openai/big");
        body["credential"].Should().BeNull();
        body["connections"]!["openai"]!["credential"]!["name"]!.GetValue<string>().Should().Be("openai-key");
    }

    [Fact]
    public async Task A_stale_write_is_a_conflict()
    {
        var (plane, _) = Make(r => r.Method == HttpMethod.Put
            ? RecordedComponent.Json("""{"error":{"code":"settings.version_conflict","message":"stale"}}""", HttpStatusCode.PreconditionFailed)
            : RecordedComponent.Status(HttpStatusCode.NotFound));
        await FluentActions.Awaiting(async () => await plane.UpdateSettingsAsync(Ana, new ModelSettings(), 0, Ct)).Should().ThrowAsync<PlaneConflictException>();
    }

    [Fact]
    public async Task Quotas_are_read_with_their_counters_and_written_in_camel_case()
    {
        var (plane, component) = Make(r => r.Method == HttpMethod.Get
            ? RecordedComponent.Json("""{"limits":{"tokensPerDay":1000,"costPerMonth":5.5},"counters":[{"kind":0,"periodStart":"2026-12-28","used":12}],"readAt":"2026-12-28T00:00:00Z"}""")
            : RecordedComponent.Status(HttpStatusCode.NoContent));
        var quotas = await plane.GetQuotasAsync(Ana, Ct);
        quotas.TokensPerDay.Should().Be(1000);
        quotas.CostPerMonth.Should().Be(5.5m);
        quotas.Used.Should().ContainSingle().Which.Should().Be(new QuotaUsage("TokensPerDay", new DateOnly(2026, 12, 28), 12));
        await plane.UpdateQuotasAsync(Ana, new ModelQuotas { TokensPerMonth = 9 }, Ct);
        component.Last.Body.Should().Be("""{"tokensPerMonth":9}""");
        component.Last.PathAndQuery.Should().Be("/manage/tenants/acme/quotas");
    }

    [Fact]
    public async Task A_connection_is_checked()
    {
        var (plane, component) = Make(_ => RecordedComponent.Json("""{"connection":"openai","reachable":true,"authenticated":false,"errorCode":"auth","modelsFound":3,"duration":"00:00:01.5000000"}"""));
        var check = await plane.CheckConnectionAsync(Ana, "openai", Ct);
        check.Should().BeEquivalentTo(new ConnectionCheckResult("openai", true, false) { ErrorCode = "auth", ModelsFound = 3, Duration = TimeSpan.FromSeconds(1.5) });
        component.Last.PathAndQuery.Should().Be("/manage/tenants/acme/connections/openai/check");
    }

    [Fact]
    public async Task Models_are_described_from_the_list_and_targets_resolved_from_the_settings()
    {
        var (plane, _) = Make(Gateway);
        (await plane.ListModelsAsync(Ana, "openai", Ct)).Select(m => m.Reference).Should().Equal("openai/mini", "openai/big");
        (await plane.DescribeAsync(Ana, "openai/big", Ct))!.Kind.Should().Be("Chat");
        (await plane.DescribeAsync(Ana, "nowhere/nothing", Ct)).Should().BeNull();
        (await plane.ResolveAsync(Ana, "route:fast", Ct))!.Models.Select(m => m.Reference).Should().Equal("openai/mini", "openai/big");
        (await plane.ResolveAsync(Ana, "default:chat", Ct))!.Models.Single().Reference.Should().Be("openai/mini");
        (await plane.ResolveAsync(Ana, "openai/big", Ct))!.Models.Single().Reference.Should().Be("openai/big");
        (await plane.ResolveAsync(Ana, "route:none", Ct)).Should().BeNull();
        (await plane.ResolveAsync(Ana, "default:rerank", Ct)).Should().BeNull();
        (await plane.EstimateCostAsync(Ana, "openai/big", 10, 10, Ct)).Should().BeNull("the gateway does not expose its prices over HTTP");
        await FluentActions.Awaiting(async () => await plane.ResolveAsync(Ana, "not a target", Ct)).Should().ThrowAsync<PlaneException>()
            .Where(e => e.Error.Code == StudioErrors.ModelBadTarget);
    }

    [Fact]
    public async Task Usage_is_summed_and_queried_with_its_filters()
    {
        var (plane, component) = Make(r => r.PathAndQuery.Contains("/sums", StringComparison.Ordinal)
            ? RecordedComponent.Json("""[{"group":{"Model":"openai/mini"},"calls":2,"inputTokens":10,"outputTokens":20,"cost":0.5,"currency":"EUR","unpricedCalls":1,"duration":"00:00:02"}]""")
            : RecordedComponent.Json("""{"records":[{"id":"u1","kind":0,"connection":"openai","model":"mini","inputTokens":1,"outputTokens":2,"cost":null,"outcome":3,"feature":"studio.playground","occurredAt":"2026-12-28T10:00:00Z","duration":"00:00:01","tags":{"runId":"r1"}}],"nextCursor":"c2"}"""));
        var from = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var sums = await plane.SumUsageAsync(Ana, new UsageSumRequest { From = from, To = from.AddDays(1), GroupBy = ["Model"], RunId = "r1" }, Ct);
        sums.Single().Cost.Should().BeNull("a group with an unpriced call has no total");
        sums.Single().PricedCost.Should().Be(0.5m);
        sums.Single().Group["Model"].Should().Be("openai/mini");
        component.Last.PathAndQuery.Should().StartWith("/manage/tenants/acme/usage/sums?from=").And.Contain("&run=r1").And.Contain("&groupBy=Model");

        await plane.SumUsageAsync(Ana, new UsageSumRequest { From = from, To = from, AllWorkspaces = true }, Ct);
        component.Last.PathAndQuery.Should().StartWith("/manage/usage/sums?");

        var page = await plane.QueryUsageAsync(Ana, new UsageQueryRequest { From = from, To = from, PageSize = 5, Cursor = "c1" }, Ct);
        page.NextCursor.Should().Be("c2");
        var record = page.Records.Single();
        record.Kind.Should().Be("Chat");
        record.Outcome.Should().Be("FailedOver");
        record.RunId.Should().Be("r1");
        component.Last.PathAndQuery.Should().Contain("&pageSize=5&cursor=c1");
    }

    [Fact]
    public async Task A_workspace_is_deleted_and_exported()
    {
        var (plane, component) = Make(r => r.Method == HttpMethod.Delete
            ? RecordedComponent.Json("""{"settingsVersions":2,"usage":{"records":5,"dailyRows":1,"counters":3}}""")
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
        var report = await plane.DeleteTenantAsync(Ana, Ct);
        report.Removed["usageRecords"].Should().Be(5);
        report.Removed["quotaCounters"].Should().Be(3);
        using var destination = new MemoryStream();
        await plane.ExportTenantAsync(Ana, destination, Ct);
        destination.ToArray().Should().Equal(1, 2, 3);
        component.Last.PathAndQuery.Should().Be("/manage/tenants/acme/export");
    }

    [Fact]
    public async Task The_chat_client_speaks_the_OpenAI_form_with_the_gateways_headers()
    {
        var (plane, component) = Make(r => r.PathAndQuery == "/v1/chat/completions"
            ? RecordedComponent.Json("""{"id":"c1","model":"openai/mini","choices":[{"message":{"role":"assistant","content":"Hi.","tool_calls":[{"id":"t1","type":"function","function":{"name":"look","arguments":"{\"q\":\"x\"}"}}]},"finish_reason":"tool_calls"}],"usage":{"prompt_tokens":3,"completion_tokens":4,"total_tokens":7}}""")
            : Gateway(r));
        var client = await plane.GetChatClientAsync(Ana, "default:chat", "studio.playground", new ModelTags { RunId = "r1", SessionId = "s1", Background = true }, Ct);
        var tool = AIFunctionFactory.Create((string q) => q, "look", "Looks.");
        var response = await client.GetResponseAsync(
            [new ChatMessage(ChatRole.System, "Be brief."), new ChatMessage(ChatRole.User, "Hello"),
             new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("t0", "look", new Dictionary<string, object?> { ["q"] = "y" })]),
             new ChatMessage(ChatRole.Tool, [new FunctionResultContent("t0", "found")])],
            new ChatOptions { Tools = [tool], Temperature = 0.1f, MaxOutputTokens = 50, ToolMode = ChatToolMode.RequireAny, ResponseFormat = ChatResponseFormat.Json, StopSequences = ["END"], TopP = 0.9f, Seed = 7 }, Ct);
        response.Text.Should().Be("Hi.");
        response.FinishReason.Should().Be(ChatFinishReason.ToolCalls);
        response.Usage!.TotalTokenCount.Should().Be(7);
        var call = response.Messages.Single().Contents.OfType<FunctionCallContent>().Single();
        call.Name.Should().Be("look");
        call.Arguments!["q"]!.ToString().Should().Be("x");

        var sent = component.Last;
        sent.Headers["X-Prism-Feature"].Should().Be("studio.playground");
        sent.Headers["X-Prism-Lane"].Should().Be("background");
        sent.Headers["X-Prism-Run-Id"].Should().Be("r1");
        sent.Headers["X-Prism-Session-Id"].Should().Be("s1");
        var body = JsonElement.Parse(sent.Body!);
        body.GetProperty("model").GetString().Should().Be("openai/mini", "a default is resolved before the call");
        body.GetProperty("messages").GetArrayLength().Should().Be(4);
        body.GetProperty("messages")[3].GetProperty("tool_call_id").GetString().Should().Be("t0");
        body.GetProperty("messages")[2].GetProperty("tool_calls")[0].GetProperty("function").GetProperty("name").GetString().Should().Be("look");
        body.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString().Should().Be("look");
        body.GetProperty("tool_choice").GetString().Should().Be("required");
        body.GetProperty("response_format").GetProperty("type").GetString().Should().Be("json_object");
        client.GetService(typeof(ChatClientMetadata)).Should().BeOfType<ChatClientMetadata>().Which.DefaultModelId.Should().Be("openai/mini");
        client.Dispose();
    }

    [Fact]
    public async Task The_chat_client_streams_text_and_gives_a_tool_call_whole_at_the_end()
    {
        const string Stream = """
            data: {"id":"c1","model":"m","choices":[{"delta":{"content":"Hel"}}]}

            data: {"id":"c1","choices":[{"delta":{"content":"lo","tool_calls":[{"index":0,"id":"t1","function":{"name":"look","arguments":"{\"q\":"}}]}}]}

            data: {"id":"c1","choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"\"x\"}"}}]},"finish_reason":"tool_calls"}],"usage":{"prompt_tokens":1,"completion_tokens":2}}

            data: [DONE]

            """;
        var (plane, component) = Make(_ => RecordedComponent.Sse(Stream.Replace("\r\n", "\n", StringComparison.Ordinal)));
        var client = await plane.GetChatClientAsync(Ana, "route:fast", "studio.chat", new ModelTags(), Ct);
        var updates = await client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "Hi")], cancellationToken: Ct).ToListAsync(Ct);
        string.Concat(updates.Select(u => u.Text)).Should().Be("Hello");
        updates.Last().FinishReason.Should().Be(ChatFinishReason.ToolCalls);
        updates.Last().Contents.OfType<FunctionCallContent>().Single().Arguments!["q"]!.ToString().Should().Be("x");
        updates.SelectMany(u => u.Contents).OfType<UsageContent>().Single().Details.OutputTokenCount.Should().Be(2);
        JsonElement.Parse(component.Last.Body!).GetProperty("model").GetString().Should().Be("route:fast");
        component.Last.Headers["X-Prism-Lane"].Should().Be("interactive");
    }

    [Fact]
    public async Task A_default_the_workspace_does_not_have_is_unknown()
    {
        var (plane, _) = Make(Gateway);
        await FluentActions.Awaiting(async () => await plane.GetChatClientAsync(Ana, "default:embedding", "f", new ModelTags(), Ct)).Should().ThrowAsync<PlaneException>()
            .Where(e => e.Error.Code == "model.unknown");
    }

    [Fact]
    public async Task The_plane_names_its_component()
    {
        var (plane, _) = Make(r => RecordedComponent.Json("{}"));
        plane.Component.Should().Be(Components.Gateway);
        plane.IsAvailable.Should().BeTrue();
        (await plane.CheckAsync(Ct)).Reachable.Should().BeTrue();
    }
}
