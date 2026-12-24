using System.Globalization;
using System.Text;
using System.Text.Json;
using A2A;
using Prism.Agents.Runs;
using Prism.Agents.Storage;

namespace Prism.Agents.Protocols.A2A;

/// <summary>What a served agent's runs become in the protocol (design 04, section 10.5): a run that completed is the agent's message, whose
/// context is the run's session; a run that failed or was cancelled is a task in that state, whose identifier is the run's and whose status
/// message is the error's code and its message, which carry no content of the run and no secret; a run that has not ended is a task that is
/// still working.</summary>
internal static class A2AMessages
{
    /// <summary>The key of the run's identifier in a message's metadata.</summary>
    public const string RunMetadata = "prism/run";

    /// <summary>The text of a message: its text parts, in order, one per line.</summary>
    public static string TextOf(Message? message)
    {
        var text = new StringBuilder();
        foreach (var part in message?.Parts ?? [])
        {
            if (part.ContentCase == PartContentCase.Text && !string.IsNullOrEmpty(part.Text))
            {
                if (text.Length > 0)
                {
                    text.Append('\n');
                }

                text.Append(part.Text);
            }
        }

        return text.ToString();
    }

    /// <summary>The answer to a message whose run ended.</summary>
    public static SendMessageResponse Answer(RunResult result, SessionId session) => result.Status == RunStatus.Completed
        ? new SendMessageResponse { Message = AgentMessage(result.Run, session, OutputOf(result)) }
        : new SendMessageResponse { Task = Task(result.Run, session, result.Status, result.Error) };

    /// <summary>The task of a run.</summary>
    public static AgentTask Task(RunId run, SessionId session, RunStatus status, AgentError? error, string? output = null)
    {
        var state = StateOf(status);
        var text = state switch
        {
            TaskState.Completed => output ?? string.Empty,
            TaskState.Failed or TaskState.Canceled => error is null ? $"The run ended {status.ToString().ToLowerInvariant()}." : $"{error.Code}: {error.Message}",
            _ => string.Create(CultureInfo.InvariantCulture, $"The run is {Describe(status)}; read it again later with GetTask."),
        };
        var task = new AgentTask
        {
            Id = run.ToString(),
            ContextId = session.ToString(),
            Status = new global::A2A.TaskStatus { State = state, Message = AgentMessage(run, session, text) },
            Metadata = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [RunMetadata] = A2AJson.Value(run.ToString()) },
        };
        if (state == TaskState.Completed)
        {
            task.Artifacts = [new Artifact { ArtifactId = "output", Name = "output", Parts = [Part.FromText(text)] }];
        }

        return task;
    }

    /// <summary>The task of a run record, with the run's output where it ended with one.</summary>
    public static AgentTask Task(RunRecord record, RunResult? result) =>
        Task(record.Id, record.Session, result?.Status ?? record.Status, result?.Error ?? record.Error, result is null ? null : OutputOf(result));

    /// <summary>The protocol's state of a run's status.</summary>
    public static TaskState StateOf(RunStatus status) => status switch
    {
        RunStatus.Completed => TaskState.Completed,
        RunStatus.Failed => TaskState.Failed,
        RunStatus.Cancelled => TaskState.Canceled,
        _ => TaskState.Working,
    };

    private static Message AgentMessage(RunId run, SessionId session, string text) => new()
    {
        Role = Role.Agent,
        MessageId = run.ToString(),
        ContextId = session.ToString(),
        Parts = [Part.FromText(text)],
        Metadata = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [RunMetadata] = A2AJson.Value(run.ToString()) },
    };

    private static string OutputOf(RunResult result) => result.Output ?? result.StructuredOutput?.GetRawText() ?? string.Empty;

    private static string Describe(RunStatus status) => status switch
    {
        RunStatus.WaitingForApproval => "waiting for an approval",
        RunStatus.WaitingForInput => "waiting for an answer from its user",
        RunStatus.Suspended => "suspended",
        RunStatus.Pending => "pending",
        _ => "running",
    };
}
