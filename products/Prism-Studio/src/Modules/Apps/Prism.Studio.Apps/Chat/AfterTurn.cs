using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Planes;

namespace Prism.Studio.Apps.Chat;

/// <summary>A turn that ended with an answer: the work that follows it.</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="App">The app.</param>
/// <param name="Session">The session.</param>
/// <param name="Run">The run.</param>
/// <param name="Answer">The answer's message; null when the run gave none.</param>
public sealed record EndedTurn(WorkspaceId Workspace, Guid App, Guid Session, RunId Run, Guid? Answer);

/// <summary>Asks for what follows a turn: the session's title after its first, and suggested follow-up questions where the app asks for them.</summary>
public interface IAfterTurn
{
    /// <summary>Queues the work that follows a turn.</summary>
    ValueTask TurnEndedAsync(EndedTurn turn, CancellationToken ct);
}

/// <summary>The work after a turn on the job queue, on the background lane: one job a turn, done once by whichever instance leases it.</summary>
public sealed class AfterTurnQueue(IJobQueue jobs) : IAfterTurn
{
    /// <summary>The queue.</summary>
    public const string Queue = "apps.after-turn";

    /// <summary>The kind of its jobs.</summary>
    public const string Kind = "turn.ended";

    /// <inheritdoc />
    public async ValueTask TurnEndedAsync(EndedTurn turn, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(turn);
        using var scope = WorkspaceScope.Begin(turn.Workspace);
        await jobs.EnqueueAsync(new JobRequest(Queue, Kind, JsonSerializer.SerializeToElement(new { app = turn.App, session = turn.Session, run = turn.Run.Value, answer = turn.Answer }))
        {
            FairKey = turn.Workspace.Value,
        }, ct);
    }

    /// <summary>The turn of a leased job.</summary>
    public static EndedTurn Read(LeasedJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var p = job.Payload;
        return new EndedTurn(new WorkspaceId(job.Workspace!), p.GetProperty("app").GetGuid(), p.GetProperty("session").GetGuid(), new RunId(p.GetProperty("run").GetString()!),
            p.TryGetProperty("answer", out var a) && a.ValueKind == JsonValueKind.String ? a.GetGuid() : null);
    }
}

/// <summary>
/// What follows a turn (T9.1; L07, section 2): after the first completed turn, a title of at most eight words asked of a model through the model
/// plane, under the feature <c>studio.chat.title</c> and on the background lane, set only where the session has no title and its person did not
/// name it; a failure leaves the first 60 characters of the first message. Where the app's settings ask, up to three follow-up questions after an
/// answer, under the feature <c>studio.chat.followups</c>; a failure suggests nothing.
/// </summary>
public sealed partial class AfterTurnWorker(IAppStore apps, ISessionStore sessions, IConversationStore conversations, ILogger<AfterTurnWorker> logger,
    IModelPlane? models = null)
{
    /// <summary>The feature a title's model call is recorded under.</summary>
    public const string TitleFeature = "studio.chat.title";

    /// <summary>The feature the follow-up questions' model call is recorded under.</summary>
    public const string FollowUpFeature = "studio.chat.followups";

    /// <summary>The model a chat's own calls use: the workspace's default chat model.</summary>
    public const string Target = "default:chat";

    /// <summary>The most words of a title.</summary>
    public const int TitleWords = 8;

    /// <summary>The length of a title made from the first message when no model gave one.</summary>
    public const int FallbackLength = 60;

    /// <summary>Does the work that follows a turn.</summary>
    public async Task RunAsync(EndedTurn turn, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(turn);
        var app = await apps.GetAsync(turn.Workspace, turn.App, ct);
        var session = await sessions.GetAsync(turn.Workspace, turn.Session, ct);
        if (app is null || session is null)
        {
            return;
        }

        var principal = AppRunner.AppPrincipal(app);
        IReadOnlyList<Message>? transcript = null;
        if (session.Title is null && !session.TitleByUser)
        {
            transcript = await sessions.ReadMessagesAsync(turn.Workspace, turn.Session, ct);
            await TitleAsync(principal, turn, transcript, ct);
        }

        if (turn.Answer is { } answer && ChatSettings.Of(app).FollowUps)
        {
            transcript ??= await sessions.ReadMessagesAsync(turn.Workspace, turn.Session, ct);
            await FollowUpsAsync(principal, turn, transcript, answer, ct);
        }
    }

    private async Task TitleAsync(Principal principal, EndedTurn turn, IReadOnlyList<Message> transcript, CancellationToken ct)
    {
        var question = transcript.FirstOrDefault(m => m.Role == "user");
        if (question is null)
        {
            return;
        }

        var answer = transcript.FirstOrDefault(m => m.Role == "assistant" && m.Run == question.Run);
        string? title = null;
        if (models is not null)
        {
            try
            {
                var client = await models.GetChatClientAsync(principal, Target, TitleFeature, Tags(turn), ct);
                var reply = await client.GetResponseAsync(
                [
                    new ChatMessage(ChatRole.System, $"Give a short title, of at most {TitleWords} words, for the conversation that begins below. Answer with the title alone, without quotation marks."),
                    new ChatMessage(ChatRole.User, answer is null ? $"Question: {Cut(question.Text, 2000)}" : $"Question: {Cut(question.Text, 2000)}\n\nAnswer: {Cut(answer.Text, 2000)}"),
                ], new ChatOptions { MaxOutputTokens = 32 }, ct);
                title = CleanTitle(reply.Text);
            }
            catch (Exception exception) when (exception is PlaneException or HttpRequestException or InvalidOperationException or NotSupportedException)
            {
                LogTitleFailed(logger, turn.Session, exception.GetType().Name);
            }
        }

        await conversations.SetTitleOnceAsync(turn.Workspace, turn.Session, title is { Length: > 0 } ? title : Fallback(question.Text), ct);
    }

    private async Task FollowUpsAsync(Principal principal, EndedTurn turn, IReadOnlyList<Message> transcript, Guid answer, CancellationToken ct)
    {
        var reply = transcript.FirstOrDefault(m => m.Id == answer);
        var question = reply is null ? null : transcript.LastOrDefault(m => m.Role == "user" && m.Run == reply.Run);
        if (reply is null || question is null || models is null)
        {
            return;
        }

        try
        {
            var client = await models.GetChatClientAsync(principal, Target, FollowUpFeature, Tags(turn), ct);
            var response = await client.GetResponseAsync(
            [
                new ChatMessage(ChatRole.System, "Suggest up to three short questions the person might ask next. Answer with a JSON object of the form {\"questions\": [\"…\"]} and nothing else."),
                new ChatMessage(ChatRole.User, $"Question: {Cut(question.Text, 2000)}\n\nAnswer: {Cut(reply.Text, 4000)}"),
            ], new ChatOptions { MaxOutputTokens = 256 }, ct);
            if (ParseFollowUps(response.Text) is { Count: > 0 } questions)
            {
                await conversations.SetSuggestionsAsync(turn.Workspace, turn.Session, answer, questions, ct);
            }
        }
        catch (Exception exception) when (exception is PlaneException or HttpRequestException or InvalidOperationException or NotSupportedException)
        {
            LogFollowUpsFailed(logger, turn.Session, exception.GetType().Name);
        }
    }

    private static ModelTags Tags(EndedTurn turn) => new()
    {
        RunId = turn.Run.Value,
        SessionId = turn.Session.ToString(),
        ResourceId = turn.App.ToString(),
        Background = true,
    };

    /// <summary>A model's title, cleaned: one line, without quotation marks or a final full stop, at most eight words and 256 characters.</summary>
    public static string? CleanTitle(string? text)
    {
        var line = (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;
        line = line.Trim().Trim('*', '#').Trim();
        if (line.StartsWith("Title:", StringComparison.OrdinalIgnoreCase))
        {
            line = line[6..].Trim();
        }

        line = line.Trim('"', '\'', '“', '”', '‘', '’').Trim().TrimEnd('.').Trim();

        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var title = string.Join(' ', words.Take(TitleWords));
        return title.Length == 0 ? null : Cut(title, PostgreSqlConversationStore.MaximumTitleLength);
    }

    /// <summary>The title of a session whose model gave none: the first 60 characters of its first message.</summary>
    public static string Fallback(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length == 0 ? ChatRoutes.Untitled : Cut(flat, FallbackLength);
    }

    /// <summary>The follow-up questions of a model's answer: three at most, distinct, of 1 to 500 characters; none without a JSON object.</summary>
    public static IReadOnlyList<string> ParseFollowUps(string? text)
    {
        var start = text?.IndexOf('{', StringComparison.Ordinal) ?? -1;
        var end = text?.LastIndexOf('}') ?? -1;
        if (text is null || start < 0 || end < start)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(text[start..(end + 1)]);
            if (!document.RootElement.TryGetProperty("questions", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            return [.. list.EnumerateArray().Where(q => q.ValueKind == JsonValueKind.String).Select(q => q.GetString()!.Trim())
                .Where(q => q.Length is > 0 and <= 500).Distinct(StringComparer.OrdinalIgnoreCase).Take(3)];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..length].TrimEnd();

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "No title could be asked of a model for the session {Session} ({Error}); it takes its first words.")]
    private static partial void LogTitleFailed(ILogger logger, Guid session, string error);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "No follow-up questions could be asked of a model for the session {Session} ({Error}).")]
    private static partial void LogFollowUpsFailed(ILogger logger, Guid session, string error);
}

/// <summary>The service of the apps role that leases the work after turns and does it, a few at a time.</summary>
public sealed partial class AfterTurnService(IJobQueue jobs, AfterTurnWorker worker, TimeProvider time, ILogger<AfterTurnService> logger) : BackgroundService
{
    private readonly string _worker = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <summary>Leases and does one batch; how many jobs it took.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var leased = await jobs.LeaseAsync(AfterTurnQueue.Queue, _worker, 8, TimeSpan.FromMinutes(2), ct);
        foreach (var job in leased)
        {
            var turn = AfterTurnQueue.Read(job);
            try
            {
                using var scope = WorkspaceScope.Begin(turn.Workspace);
                await worker.RunAsync(turn, ct);
                await jobs.CompleteAsync(job.Id, _worker, CancellationToken.None);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, job.Id, exception.GetType().Name);
                await jobs.FailAsync(job.Id, _worker, job.Attempts < 3 ? time.GetUtcNow().AddSeconds(30) : null, CancellationToken.None);
            }
        }

        return leased.Count;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            int taken;
            try
            {
                taken = await RunOnceAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, Guid.Empty, exception.GetType().Name);
                taken = 0;
            }

            if (taken == 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), time, stoppingToken);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The work after a turn of job {Job} failed ({Error}).")]
    private static partial void LogFailed(ILogger logger, Guid job, string error);
}
