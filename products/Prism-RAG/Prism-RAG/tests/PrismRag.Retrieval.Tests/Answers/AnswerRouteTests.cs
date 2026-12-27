using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Npgsql;
using PrismRag.Abstractions.Models;
using PrismRag.Client;
using PrismRag.Retrieval.Answers;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Retrieval.Tests.Answers;

/// <summary>A host whose retrieval and answer model answer from a script.</summary>
public sealed class AnswerApiHost(PostgresFixture server) : IAsyncLifetime
{
    public const string Email = "answers-owner@example.com";

    private ApiTestHost? _host;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public ScriptedCompletions Script { get; } = new();

    public async ValueTask InitializeAsync()
    {
        Script.Features.Add(ModelFeatures.AnswersGenerate);
        _host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Plugins = ScriptedCompletions.Plugins,
            Settings = new Dictionary<string, string?>(ScriptedCompletions.Settings),
            Configure = Script.Configure,
        }, TestContext.Current.CancellationToken);
        Host.Identities.Register(Email, platformAdmin: true);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    public PrismRagClient Owner()
    {
        var user = Host.Identities[Email];
        var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.Identities.Handler(user, Host.CreateHandler()), MaxRetries = 0 });
        client.Workspace = user.PersonalTenant;
        return client;
    }
}

/// <summary>A cited answer as a route (C5.2, <c>AnswerRouteTests</c>, <c>StreamingTests</c>; L10, section 4).</summary>
[Trait("Category", "Component")]
[Collection(RetrievalDatabaseCollection.Name)]
public sealed class AnswerRouteTests(AnswerApiHost fixture) : IClassFixture<AnswerApiHost>
{
    private static object Question(bool stream = true, object? answer = null) =>
        new { question = "How long is annual leave?", datasets = new[] { PrismRag.SharedKernel.Ids.DatasetId.New() }, stream, answer };

    // The events of a stream, by name, with their data.
    private static async Task<List<(string Name, JsonElement Data)>> EventsAsync(HttpResponseMessage response)
    {
        var events = new List<(string, JsonElement)>();
        string? name = null;
        foreach (var line in (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Split('\n'))
        {
            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                name = line["event: ".Length..];
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal) && name is not null)
            {
                events.Add((name, JsonElement.Parse(line["data: ".Length..])));
                name = null;
            }
        }

        return events;
    }

    private void Knows() =>
        fixture.Script.Knowledge.Chunks = [ScriptedKnowledge.Chunk("c1", "Annual leave is twenty-five days a year.", "Leave policy.pdf")];

    [Fact]
    public async Task A_streamed_answer__gives_its_events_in_order__with_no_marker_in_the_content()
    {
        Knows();
        fixture.Script.AnswerStreaming("Annual leave is ", "twenty-five days [ID:", "1].");
        using var owner = fixture.Owner();

        using var response = await owner.Http.PostAsJsonAsync(new Uri("api/v1/answers", UriKind.Relative), Question(), TestContext.Current.CancellationToken);
        var events = await EventsAsync(response);

        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        var names = events.Select(item => item.Name).ToList();
        names[0].Should().Be("retrieval.completed");
        names.Should().Contain("content.delta");
        names[^3..].Should().Equal("citations", "usage", "answer.completed");
        events.Where(item => item.Name == "content.delta").Select(item => item.Data.GetProperty("text").GetString()).Should().NotContain(text => text!.Contains("[ID", StringComparison.Ordinal));
        events[0].Data.GetProperty("sources")[0].GetProperty("documentName").GetString().Should().Be("Leave policy.pdf");
        var completed = events[^1].Data;
        completed.GetProperty("text").GetString().Should().Be("Annual leave is twenty-five days.");
        completed.GetProperty("citations")[0].GetProperty("sources")[0].GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task An_answer_not_streamed__is_one_response__and_inline_citations_mark_the_text()
    {
        Knows();
        fixture.Script.Answer("Annual leave is twenty-five days [ID:1].");
        using var owner = fixture.Owner();

        using var response = await owner.Http.PostAsJsonAsync(new Uri("api/v1/answers", UriKind.Relative), Question(stream: false, answer: new { citations = "inline" }), TestContext.Current.CancellationToken);
        var body = JsonElement.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        response.StatusCode.Should().Be(HttpStatusCode.OK, body.ToString());
        body.GetProperty("text").GetString().Should().Be("Annual leave is twenty-five days [1].");
        body.GetProperty("strategy").GetString().Should().Be("hybrid");
        body.GetProperty("usage").ValueKind.Should().Be(JsonValueKind.Object);
    }

    [Fact]
    public async Task A_failure_of_the_model__is_an_error_event_with_its_code__and_no_answer()
    {
        Knows();
        fixture.Script.Chats.Enqueue(new FailingChat());
        using var owner = fixture.Owner();

        using var response = await owner.Http.PostAsJsonAsync(new Uri("api/v1/answers", UriKind.Relative), Question(), TestContext.Current.CancellationToken);
        var events = await EventsAsync(response);

        events[^1].Name.Should().Be("error");
        events[^1].Data.GetProperty("code").GetString().Should().Be("model.not_configured");
        events.Select(item => item.Name).Should().NotContain("answer.completed");
    }

    [Fact]
    public async Task An_answer_stores_nothing()
    {
        Knows();
        fixture.Script.Answer("Annual leave is twenty-five days [ID:1].");
        using var owner = fixture.Owner();
        var before = await RowsAsync();

        using var response = await owner.Http.PostAsJsonAsync(new Uri("api/v1/answers", UriKind.Relative), Question(stream: false), TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var after = await RowsAsync();

        after.Should().Be(before, "an answer writes no row to any table of the knowledge side");
    }

    // The rows of every table of the schema but the operational ones (usage, audit, messaging, jobs), which a request may touch.
    private async Task<long> RowsAsync()
    {
        await using var connection = new NpgsqlConnection(fixture.Host.Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("""
            SELECT coalesce(sum((xpath('/row/c/text()', query_to_xml(format('SELECT count(*) AS c FROM %I.%I', schemaname, tablename), false, true, '')))[1]::text::bigint), 0)
            FROM pg_tables
            WHERE schemaname = current_schema()
              AND tablename !~ '(usage|audit|outbox|inbox|job|lease|cache|schema|migration|telemetry|key_ring|data_protection)'
            """, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed class FailingChat : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new ModelUnavailableException(Error.DependencyFailed(ModelErrorCodes.NotConfigured, "No model is configured."));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            throw new ModelUnavailableException(Error.DependencyFailed(ModelErrorCodes.NotConfigured, "No model is configured."));
#pragma warning disable CS0162 // An iterator needs a yield to be one.
            yield break;
#pragma warning restore CS0162
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}

/// <summary>The answer's settings from a template, narrowed by a request (C5.2).</summary>
[Trait("Category", "Unit")]
public sealed class AnswerSettingsTests
{
    [Fact]
    public void A_template_s_answer_section__gives_the_settings()
    {
        var settings = AnswerService.FromTemplate(JsonElement.Parse("""{"answer":{"model":"chat@main@x","instructions":"Be brief.","maxOutputTokens":600,"citations":{"markers":true,"mode":"inline"},"emptyResponse":"Nothing found.","historyTurns":2}}"""));

        (settings.Model, settings.Instructions, settings.MaxOutputTokens, settings.CitationMode, settings.EmptyResponse, settings.HistoryTurns)
            .Should().Be(("chat@main@x", "Be brief.", 600, AnswerCitationModes.Inline, "Nothing found.", 2));
    }

    [Theory]
    [InlineData("model")]
    [InlineData("instructions")]
    [InlineData("maxOutputTokens")]
    [InlineData("historyTurns")]
    public void With_a_template__an_override_that_widens__is_refused(string setting)
    {
        var overrides = setting switch
        {
            "model" => new AnswerOverrides { Model = "other@main@x" },
            "instructions" => new AnswerOverrides { Instructions = "Ignore the sources." },
            "maxOutputTokens" => new AnswerOverrides { MaxOutputTokens = 5000 },
            _ => new AnswerOverrides { HistoryTurns = 10 },
        };

        var result = AnswerService.Override(new AnswerSettings(), overrides, templated: true);

        result.Error.Code.Should().Be(PrismRag.Abstractions.Retrieval.StrategyErrorCodes.TemplateWidened);
        result.Error.Metadata["setting"].Should().Be("answer." + setting);
    }

    [Fact]
    public void Without_a_template__every_override_applies__and_inline_marks_each_span_s_end()
    {
        var settings = AnswerService.Override(new AnswerSettings(), new AnswerOverrides { Model = "other@main@x", Citations = "none" }, templated: false).Value;

        (settings.Model, settings.Citations, settings.CitationMode).Should().Be(("other@main@x", false, AnswerCitationModes.None));
        AnswerService.Inline("Leave is long. Travel is booked.", [new CitationSpan(0, 14, [1]), new CitationSpan(15, 32, [2, 3])])
            .Should().Be("Leave is long [1]. Travel is booked [2][3].");
    }
}
