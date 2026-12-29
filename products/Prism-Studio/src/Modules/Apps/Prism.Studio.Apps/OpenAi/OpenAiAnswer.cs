using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Studio.Apps.OpenAi;

/// <summary>What the OpenAI form reads from a run's events (L07, section 9), whichever shape it answers in: the usage, the citations, the final
/// text, the request a parked run waits on, and how the run ended. Its writers add the deltas, the reasoning and the tool calls.</summary>
/// <param name="run">The run.</param>
/// <param name="session">The session the run continues, or null for none.</param>
/// <param name="workspace">The workspace, for the routes that answer a parked run.</param>
/// <param name="component">The component that runs it: a flow parks with <c>run.suspended</c> after its request, an agent with the request.</param>
public sealed class OpenAiAnswer(RunId run, Guid? session, WorkspaceId workspace, RunComponent component = RunComponent.Agents)
{
    private bool _suspended;

    /// <summary>The run.</summary>
    public RunId Run { get; } = run;

    /// <summary>The session, or null for a run with none.</summary>
    public Guid? Session { get; } = session;

    /// <summary>The prompt tokens, from the run's <c>usage</c>.</summary>
    public long InputTokens { get; private set; }

    /// <summary>The completion tokens, from the run's <c>usage</c>.</summary>
    public long OutputTokens { get; private set; }

    /// <summary>The run's <c>citations</c> event's data, when it had one.</summary>
    public JsonElement? Citations { get; private set; }

    /// <summary>The final text of <c>message.completed</c>, without citation markers.</summary>
    public string? CompletedText { get; private set; }

    /// <summary>The request a parked run waits on, as <c>prism.pending</c> carries it.</summary>
    public JsonObject? Pending { get; private set; }

    /// <summary>The question a parked run asks, which is the answer's text when it produced none.</summary>
    public string? Question { get; private set; }

    /// <summary>The code and message of a run that failed or was cancelled.</summary>
    public (string Code, string Message)? Failure { get; private set; }

    /// <summary>Whether the answer is complete: the run ended, or parked.</summary>
    public bool Ended { get; private set; }

    /// <summary>Reads an event into what every shape shares.</summary>
    public void Read(StudioEvent item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var data = item.Data;
        switch (item.Type)
        {
            case "usage":
                var usage = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("usage", out var inner) && inner.ValueKind == JsonValueKind.Object ? inner : data;
                InputTokens = Tokens(usage, "inputTokens", "input_tokens", "promptTokens", "prompt_tokens");
                OutputTokens = Tokens(usage, "outputTokens", "output_tokens", "completionTokens", "completion_tokens");
                break;
            case "citations" when data.ValueKind == JsonValueKind.Object:
                Citations = data.Clone();
                break;
            case "message.completed":
                CompletedText = OpenAiRequests.Text(data, "text") is { Length: > 0 } text ? (CompletedText is null ? text : CompletedText + text) : CompletedText;
                break;
            case "input.requested" or "approval.requested" when Pending is null:
                Pending = PendingOf(item);
                Question = item.Type == "input.requested" ? OpenAiRequests.Text(data, "question") : null;
                Ended = component == RunComponent.Agents || _suspended;
                break;
            case "run.suspended":
                _suspended = true;
                Ended = Ended || Pending is not null;
                break;
            case "run.completed":
                Ended = true;
                break;
            case "run.failed" or "run.cancelled":
                Failure = (OpenAiRequests.Text(data, "code") ?? item.Type, OpenAiRequests.Text(data, "message") ?? (item.Type == "run.cancelled" ? "The run was cancelled." : "The run failed."));
                Ended = true;
                break;
        }
    }

    /// <summary>The extension fields every answer carries: <c>prism.run</c>, <c>prism.session</c> when there is one, <c>prism.citations</c> and
    /// <c>prism.pending</c> when the run gave them.</summary>
    public void Extend(JsonObject target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target["prism.run"] = Run.Value;
        if (Session is { } id)
        {
            target["prism.session"] = id.ToString();
        }

        if (Citations is { } citations)
        {
            target["prism.citations"] = JsonNode.Parse(citations.GetRawText());
        }

        if (Pending is { } pending)
        {
            target["prism.pending"] = pending.DeepClone();
        }
    }

    // The request, with where it is answered: a question through the run's routes, an approval in the inbox by its assignees.
    private JsonObject PendingOf(StudioEvent item)
    {
        var data = item.Data;
        var request = OpenAiRequests.Text(data, "requestId") ?? string.Empty;
        var input = item.Type == "input.requested";
        var runs = $"/api/v1/workspaces/{workspace.Value}/runs/{Uri.EscapeDataString(Run.Value)}";
        var pending = new JsonObject
        {
            ["runId"] = Run.Value,
            ["requestId"] = request,
            ["kind"] = input ? "input" : "approval",
            ["run"] = runs,
        };
        if (request.Length > 0)
        {
            pending["inboxId"] = InboxIds.For(component == RunComponent.Workflow ? InboxIds.Workflow : InboxIds.Agents, Run, request);
            if (input)
            {
                pending["answer"] = $"{runs}/inputs/{Uri.EscapeDataString(request)}";
            }
        }

        foreach (var name in new[] { "question", "nodeId", "tool", "schema", "expiresAt" })
        {
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null)
            {
                pending[name] = JsonNode.Parse(value.GetRawText());
            }
        }

        return pending;
    }

    private static long Tokens(JsonElement usage, params string[] names)
    {
        if (usage.ValueKind != JsonValueKind.Object)
        {
            return 0;
        }

        foreach (var property in usage.EnumerateObject())
        {
            if (names.Any(n => string.Equals(n, property.Name, StringComparison.OrdinalIgnoreCase)) && property.Value.ValueKind == JsonValueKind.Number
                && property.Value.TryGetInt64(out var value))
            {
                return value;
            }
        }

        return 0;
    }

    /// <summary>An identifier for OpenAI's shapes made from the run's: letters and digits only.</summary>
    public static string IdOf(string prefix, RunId run) =>
        prefix + string.Concat(run.Value.Where(char.IsAsciiLetterOrDigit));
}
