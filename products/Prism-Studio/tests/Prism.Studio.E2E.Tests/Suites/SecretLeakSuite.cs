using System.Net;
using System.Text.Json;
using Npgsql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests.Suites;

/// <summary>T12.5, <c>SecretLeakSuite</c> (STU-SEC-3; design 09, section 5.3): marker secrets set on every kind of credential the product holds,
/// the model provider's, a workspace secret, a tool's credential that a run uses, and the secrets Studio makes and shows once (a webhook
/// subscription's signing secret, an embed token), then searched for everywhere they must not be: every response of every route a member can read, the host's logs
/// and spans (JSON lines, at Debug), the run's and the inbox's events, every row of every schema of the database in plain text (documents,
/// artefacts, versions, the components' tables), the solution's package, the workspace's package and the audit trail's export, and every request
/// the model was sent. A secret is found only where it belongs: the tool's credential in the tool's own request, and a value made once in the
/// answer that made it.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed class SecretLeakSuite(PostgreSqlFixture postgres)
{
    private const string Provider = "MARK-PROVIDER-3e71", Marker = "MARK-LEAK-b24f";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_marker_secret_appears_in_no_response_log_trace_event_row_artefact_export_or_model_context()
    {
        await using var host = await TwoWorkspaceHost.StartAsync(postgres, settings =>
        {
            settings["Prism:Gateway:Secrets:openai-test"] = "sk-" + Provider;
            settings["Prism:Studio:Telemetry:JsonLogs"] = "true";
            settings["Prism:Studio:Telemetry:LogSpans"] = "true";
            settings["Logging:LogLevel:Prism"] = "Debug";
        });
        var filled = await host.FillAsync("acme", TwoWorkspaceHost.AcmeMember, TwoWorkspaceHost.AcmeApp, Marker);
        using var member = host.Client(TwoWorkspaceHost.AcmeMember);
        var markers = new List<string> { Provider, $"{Marker}-secret", $"{Marker}-credential" };

        // The tool's credential, used by a test run of the published design's draft: the lookup reaches the service with it.
        var (_, draftText, draft) = await TwoWorkspaceHost.SendAsync(member, HttpMethod.Get, "workspaces/acme/solutions/support/designs/helper/draft", null);
        draft.ValueKind.Should().Be(JsonValueKind.Object, draftText);
        var events = new List<string>();
        using (var run = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/workspaces/acme/solutions/support/designs/helper/draft:run", UriKind.Relative))
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { draftHash = draft.GetProperty("documentHash").GetString(), input = new { text = "Please look up order L-77." } }),
        })
        {
            using var response = await member.SendAsync(run, HttpCompletionOption.ResponseHeadersRead, Ct);
            events.Add(await ReadAsync(response, TimeSpan.FromSeconds(30)));
        }

        host.Model.Lookups.Should().Contain("L-77", "the test run called the tool");
        host.Model.LookupAuthorizations.Should().Contain(a => a.Contains($"{Marker}-credential", StringComparison.Ordinal), "the tool's own request carries its credential");

        // The secrets Studio makes and shows once.
        var (subscribed, subscribedText, subscription) = await TwoWorkspaceHost.SendAsync(member, HttpMethod.Post, "workspaces/acme/webhook-subscriptions",
            new { url = "https://hooks.example/published", events = new[] { "studio.design.published" }, description = "Releases" });
        subscribed.Should().Be(HttpStatusCode.Created, subscribedText);
        markers.Add(subscription.GetProperty("secret").GetString()!);
        var (_, appText, app) = await TwoWorkspaceHost.SendAsync(member, HttpMethod.Get, "workspaces/acme/apps/orders", null);
        var (embedded, embedText, embed) = await TwoWorkspaceHost.SendAsync(member, HttpMethod.Post, "workspaces/acme/embed-tokens",
            new { app = app.GetProperty("id").GetString(), name = "site", origins = new[] { "https://shop.example" } });
        embedded.Should().Be(HttpStatusCode.Created, embedText + appText);
        markers.Add(embed.GetProperty("value").GetString()!);

        // The run's and the inbox's events, replayed.
        using (var replay = await member.GetAsync(new Uri($"/api/v1/workspaces/acme/runs/{filled.Run}/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, Ct))
        {
            events.Add(await ReadAsync(replay, TimeSpan.FromSeconds(5)));
        }

        using (var inbox = await member.GetAsync(new Uri("/api/v1/workspaces/acme/inbox/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, Ct))
        {
            events.Add(await ReadAsync(inbox, TimeSpan.FromSeconds(3)));
        }

        // The exports: the solution's package (made by FillAsync), the workspace's package and the audit trail.
        var exports = new List<string>
        {
            filled.Export,
            await OperationFileAsync(member, "package:export"),
            await OperationFileAsync(member, "audit:export")
        };

        // Every route a member can read, with the workspace's identifiers.
        var responses = new List<(string Route, string Text)>();
        foreach (var (method, template) in IsolationSuite.Routes().Where(r => r.Method == HttpMethod.Get))
        {
            var path = IsolationSuite.Fill(template, "acme", filled.Parameters);
            var (_, text) = await IsolationSuite.SweepAsync(member, method, path, null);
            responses.Add((path, text));
        }

        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        var logs = host.Host.Output;
        var rows = await RowsHoldingAsync(host.Owner, markers);
        var model = host.Model.Requests.Select(r => r.ToJsonString()).ToList();

        var found = new List<string>();
        foreach (var marker in markers)
        {
            var label = marker == Provider ? "the provider's credential" : marker.StartsWith(Marker, StringComparison.Ordinal) ? marker : $"a value made once ({marker[..6]}…)";
            found.AddRange(responses.Where(r => r.Text.Contains(marker, StringComparison.Ordinal)).Select(r => $"{label} in the response of GET {r.Route}"));
            if (logs.Contains(marker, StringComparison.Ordinal))
            {
                found.Add($"{label} in the host's logs or spans");
            }

            found.AddRange(events.Where(e => e.Contains(marker, StringComparison.Ordinal)).Select(_ => $"{label} in an event stream"));
            found.AddRange(exports.Where(e => e.Contains(marker, StringComparison.Ordinal)).Select(_ => $"{label} in an export"));
            found.AddRange(model.Where(m => m.Contains(marker, StringComparison.Ordinal)).Select(_ => $"{label} in the model's context"));
            found.AddRange(rows.Where(r => r.Marker == marker).Select(r => $"{label} in plain text in {r.Table}"));
        }

        RequirementEvidence.Write("STU-SEC-3", nameof(SecretLeakSuite), new
        {
            markers = markers.Count,
            kinds = new[] { "model provider's credential", "workspace secret", "tool credential used by a run", "webhook subscription's signing secret", "embed token" },
            responsesSearched = responses.Count,
            logBytes = logs.Length,
            eventStreams = events.Count,
            exports = exports.Count,
            modelRequests = model.Count,
            databaseSearched = "every table of prism_studio, prism_gateway, prism_agents and the workflow's schema, as text and bytes",
            found,
        });
        TestContext.Current.TestOutputHelper?.WriteLine($"STU-SEC-3: {markers.Count} markers; {responses.Count} responses, {logs.Length} bytes of logs, {events.Count} event streams, " +
            $"{exports.Count} exports, {model.Count} model requests and the database searched; found {found.Count}");
        model.Should().NotBeEmpty();
        found.Should().BeEmpty("a secret reaches no response, log, trace, event, row in plain text, export or model context");
    }

    private static async Task<string> ReadAsync(HttpResponseMessage response, TimeSpan within)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        stop.CancelAfter(within);
        var text = new System.Text.StringBuilder();
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(stop.Token);
            using var reader = new StreamReader(body);
            while (await reader.ReadLineAsync(stop.Token) is { } line)
            {
                text.Append(line).Append('\n');
                if (line.StartsWith("event: run.completed", StringComparison.Ordinal) || line.StartsWith("event: run.failed", StringComparison.Ordinal))
                {
                    // The rest of the stream holds the event's data line.
                    text.Append(await reader.ReadLineAsync(stop.Token)).Append('\n');
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
        }

        return text.ToString();
    }

    /// <summary>Starts an export and returns what it gave: a package in the operation's result (T12.1), or the file its operation made (the audit
    /// trail's), followed from the operation the answer names.</summary>
    private static async Task<string> OperationFileAsync(HttpClient member, string action)
    {
        using var started = await member.PostAsync(new Uri($"/api/v1/workspaces/acme/{action}", UriKind.Relative), System.Net.Http.Json.JsonContent.Create(new { }), Ct);
        var text = await started.Content.ReadAsStringAsync(Ct);
        started.StatusCode.Should().BeOneOf([HttpStatusCode.OK, HttpStatusCode.Accepted], text);
        var operation = JsonElement.Parse(text);
        var location = started.Headers.Location ?? new Uri($"/api/v1/workspaces/acme/operations/{operation.GetProperty("id").GetString()}", UriKind.Relative);
        for (var attempt = 0; attempt < 60; attempt++)
        {
            var state = operation.GetProperty("state").GetString();
            if (state == "succeeded")
            {
                var result = operation.TryGetProperty("result", out var r) ? r.ToString() : string.Empty;
                using var file = await member.GetAsync(new Uri($"/api/v1/workspaces/acme/exports/{location.OriginalString.Split('/')[^1]}.jsonl", UriKind.Relative), Ct);
                return result + (file.IsSuccessStatusCode ? await file.Content.ReadAsStringAsync(Ct) : string.Empty);
            }

            state.Should().BeOneOf(["queued", "running"], operation.ToString());
            await Task.Delay(500, Ct);
            operation = JsonElement.Parse(await member.GetStringAsync(location, Ct));
        }

        throw new TimeoutException($"{action} did not finish.");
    }

    /// <summary>Every table of every schema of the database whose rows hold one of the markers in plain text: as text, and in its byte columns.</summary>
    private static async Task<List<(string Table, string Marker)>> RowsHoldingAsync(string owner, IReadOnlyList<string> markers)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        var tables = new List<(string Schema, string Table, List<string> Bytes)>();
        await using (var list = new NpgsqlCommand("""
            SELECT c.table_schema, c.table_name, array_remove(array_agg(CASE WHEN c.data_type = 'bytea' THEN c.column_name END), NULL)
              FROM information_schema.columns c JOIN information_schema.tables t ON t.table_schema = c.table_schema AND t.table_name = c.table_name
             WHERE t.table_type = 'BASE TABLE' AND c.table_schema NOT IN ('pg_catalog', 'information_schema')
             GROUP BY c.table_schema, c.table_name
            """, connection))
        await using (var reader = await list.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                tables.Add((reader.GetString(0), reader.GetString(1), [.. reader.GetFieldValue<string[]>(2)]));
            }
        }

        var found = new List<(string, string)>();
        foreach (var (schema, table, bytes) in tables)
        {
            foreach (var marker in markers)
            {
                var conditions = new List<string> { "t::text LIKE '%' || @m || '%'" };
                conditions.AddRange(bytes.Select(b => $"position(convert_to(@m, 'UTF8') in t.\"{b}\") > 0"));
                await using var command = new NpgsqlCommand($"SELECT EXISTS (SELECT 1 FROM \"{schema}\".\"{table}\" t WHERE {string.Join(" OR ", conditions)})", connection);
                command.Parameters.AddWithValue("m", marker);
                if ((bool)(await command.ExecuteScalarAsync(Ct))!)
                {
                    found.Add(($"{schema}.{table}", marker));
                }
            }
        }

        return found;
    }
}
