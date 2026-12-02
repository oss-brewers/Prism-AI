using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Storage;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.Agents.Infrastructure;
using PrismRag.AI.Conversations;
using PrismRag.AI.Runs;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Documents;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Application;

/// <summary>
/// The sessions of an agent (FR-AGT-046): each the caller's own, listed newest first, read with their messages, renamed
/// and deleted with their messages and attachments.
/// </summary>
internal sealed class Sessions(AgentsDbContext context, IWorkspaceContext workspace, IBlobStore blobs, TimeProvider timeProvider)
{
    public static Error NotFound { get; } = Error.NotFound(AgentsErrors.SessionNotFound, "The agent has no session of this id that is yours.");

    public async Task<Result<SessionDto>> CreateAsync(WorkspaceId workspaceId, AgentId agentId, CreateSessionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.User is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "A session is a user's.");
        }

        if (await Agents.FindAsync(context, agentId, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        var session = new AgentSession(new IdFactory(timeProvider).NewGuid(), workspaceId, agentId, user, AgentSession.TitleOf(request.Title, agent.Name), timeProvider.GetUtcNow());
        context.Sessions.Add(session);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(session);
    }

    public async Task<IReadOnlyList<SessionDto>> ListAsync(AgentId agentId, CancellationToken cancellationToken)
    {
        var sessions = await context.Sessions.AsNoTracking().Live().Where(session => session.AgentId == agentId && session.UserId == workspace.User && session.ExternalUser == null)
            .OrderByDescending(session => session.UpdatedAt).Take(200).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. sessions.Select(Dto)];
    }

    public async Task<Result<SessionDetailDto>> GetAsync(AgentId agentId, Guid id, CancellationToken cancellationToken)
    {
        if (await FindAsync(agentId, id, cancellationToken).ConfigureAwait(false) is not { } session)
        {
            return NotFound;
        }

        var messages = await context.Messages.AsNoTracking().Where(message => message.SessionId == id).OrderBy(message => message.Seq).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new SessionDetailDto(Dto(session), [.. messages.Select(message => new SessionMessageDto(message.Seq, message.Role, message.Content, message.RunId, message.Attachments, message.CreatedAt))]);
    }

    public async Task<Result<SessionDto>> RenameAsync(AgentId agentId, Guid id, RenameSessionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await FindAsync(agentId, id, cancellationToken).ConfigureAwait(false) is not { } session)
        {
            return NotFound;
        }

        if (!session.Rename(request.Title, timeProvider.GetUtcNow()))
        {
            return new ValidationError("title", "Give the session a title.");
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(session);
    }

    /// <summary>Deletes the session with its messages and its attachments, whose files go with them.</summary>
    public async Task<Result<bool>> DeleteAsync(AgentId agentId, Guid id, CancellationToken cancellationToken)
    {
        if (await FindAsync(agentId, id, cancellationToken).ConfigureAwait(false) is not { } session)
        {
            return NotFound;
        }

        var attachments = await context.Attachments.Where(attachment => attachment.OwnerKind == Attachment.SessionOwner && attachment.OwnerId == id).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var attachment in attachments)
        {
            await blobs.DeleteAsync(BlobKey.Parse(attachment.BlobKey), cancellationToken).ConfigureAwait(false);
        }

        context.Attachments.RemoveRange(attachments);
        await context.Messages.Where(message => message.SessionId == id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        session.Delete(timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private Task<AgentSession?> FindAsync(AgentId agentId, Guid id, CancellationToken cancellationToken) =>
        context.Sessions.Live().FirstOrDefaultAsync(session => session.Id == id && session.AgentId == agentId && session.UserId == workspace.User, cancellationToken);

    private static SessionDto Dto(AgentSession session) => new(session.Id, session.Title, Agents.Json(session.Variables), session.Turns, session.CreatedAt, session.UpdatedAt);
}

/// <summary>The sessions as the agent nodes read them (<see cref="IAgentSessionStore"/>): in the run's workspace scope.</summary>
internal sealed class AgentSessionStore(AgentsDbContext context, TimeProvider timeProvider) : IAgentSessionStore
{
    public async Task<IReadOnlyList<HistoryMessage>> ReadHistoryAsync(Guid session, CancellationToken cancellationToken) =>
        await context.Messages.AsNoTracking().Where(message => message.SessionId == session).OrderBy(message => message.Seq)
            .Select(message => new HistoryMessage(message.Role, message.Content, null)).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task<JsonElement?> GetStateAsync(Guid session, string key, CancellationToken cancellationToken) =>
        (await context.Sessions.AsNoTracking().FirstOrDefaultAsync(found => found.Id == session, cancellationToken).ConfigureAwait(false))?.StateOf(key);

    public async Task SaveStateAsync(Guid session, string key, JsonElement state, CancellationToken cancellationToken)
    {
        if (await context.Sessions.FirstOrDefaultAsync(found => found.Id == session, cancellationToken).ConfigureAwait(false) is { } found)
        {
            found.SaveState(key, state, timeProvider.GetUtcNow());
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// The files given to an agent's runs (FR-AGT-054): uploaded by a user for their next run, kept with the session of the
/// run that takes them, parsed on demand by the parser the file's format selects, never added to a dataset.
/// </summary>
internal sealed class Attachments(AgentsDbContext context, IWorkspaceContext workspace, IBlobStore blobs, IServiceProvider services, IOptions<AgentsOptions> options, TimeProvider timeProvider)
{
    public static Error NotFound { get; } = Error.NotFound(AgentsErrors.AttachmentNotFound, "There is no attachment of this id that is yours.");

    public async Task<Result<AttachmentDto>> UploadAsync(WorkspaceId workspaceId, AgentId agentId, string name, string? mediaType, Stream content, CancellationToken cancellationToken, UserId? uploader = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        if ((uploader ?? workspace.User) is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "An attachment is a user's.");
        }

        if (await Agents.FindAsync(context, agentId, cancellationToken).ConfigureAwait(false) is null)
        {
            return Agents.NotFound;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return new ValidationError("file", "The file has a name.");
        }

        var id = new IdFactory(timeProvider).NewGuid();
        var key = BlobKey.Artifact(workspaceId, $"attachment-{id:N}", "content");
        var limit = options.Value.MaximumAttachmentBytes;
        await using (var bounded = new LimitedStream(content, limit))
        {
            try
            {
                await blobs.PutAsync(key, bounded, new BlobPutOptions { ContentType = mediaType ?? "application/octet-stream" }, cancellationToken).ConfigureAwait(false);
            }
            catch (LimitedStream.TooLongException)
            {
                await blobs.DeleteAsync(key, cancellationToken).ConfigureAwait(false);
                return Error.PayloadTooLarge(AgentsErrors.AttachmentUnreadable, $"An attachment has at most {limit} bytes.");
            }

            var now = timeProvider.GetUtcNow();
            var attachment = new Attachment(id, workspaceId, agentId, user, Path.GetFileName(name), mediaType ?? "application/octet-stream", bounded.BytesRead, key.Value, now, now + options.Value.AttachmentLifetime);
            context.Attachments.Add(attachment);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return Dto(attachment);
        }
    }

    public async Task<Result<AttachmentDto>> GetAsync(AgentId agentId, Guid id, CancellationToken cancellationToken) =>
        await FindAsync(agentId, id, cancellationToken).ConfigureAwait(false) is { } found ? Dto(found) : NotFound;

    /// <summary>The attachment's text, read by the parser its format selects.</summary>
    public async Task<Result<AttachmentTextDto>> TextAsync(WorkspaceId workspaceId, AgentId agentId, Guid id, CancellationToken cancellationToken)
    {
        if (await FindAsync(agentId, id, cancellationToken).ConfigureAwait(false) is not { } attachment)
        {
            return NotFound;
        }

#pragma warning disable CA1308 // File extensions are compared in lower case, as the parsers declare their formats.
        var extension = Path.GetExtension(attachment.Name).TrimStart('.').ToLowerInvariant();
#pragma warning restore CA1308
        var file = new SourceFileInfo(attachment.Name, extension, attachment.SizeBytes, attachment.MediaType);
        var parser = new ParserSelector(new ParserRegistry(services.GetServices<IDocumentParser>())).Select(file, new ParserOptions());
        if (parser is null)
        {
            return Error.Unprocessable(AgentsErrors.AttachmentUnreadable, $"No parser reads files of the format '{extension}'.");
        }

        await using var stream = await blobs.OpenReadAsync(BlobKey.Parse(attachment.BlobKey), null, cancellationToken).ConfigureAwait(false);
        var parsed = await parser.ParseAsync(
            new ParseRequest { Workspace = workspaceId, Document = DocumentId.FromGuid(attachment.Id), File = file, Content = stream },
            new Progress<StageProgress>(),
            cancellationToken).ConfigureAwait(false);
        return new AttachmentTextDto(attachment.Id, parser.Descriptor.Id, TextOf(parsed));
    }

    /// <summary>Deletes an attachment no run took yet, or one of the caller's sessions keeps, with its file.</summary>
    public async Task<Result<bool>> DeleteAsync(AgentId agentId, Guid id, CancellationToken cancellationToken)
    {
        if (await FindAsync(agentId, id, cancellationToken).ConfigureAwait(false) is not { } attachment)
        {
            return NotFound;
        }

        await blobs.DeleteAsync(BlobKey.Parse(attachment.BlobKey), cancellationToken).ConfigureAwait(false);
        context.Attachments.Remove(attachment);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>The text of a parsed document: its blocks' text, a blank line between them.</summary>
    public static string TextOf(ParsedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = new StringBuilder();
        foreach (var block in document.Blocks)
        {
            var piece = block switch
            {
                HeadingBlock heading => heading.Text,
                ParagraphBlock paragraph => paragraph.Text,
                ListItemBlock item => item.Text,
                CodeBlock code => code.Text,
                HeaderFooterBlock headerFooter => headerFooter.Text,
                MediaSegmentBlock segment => segment.Text,
                FormulaBlock formula => formula.Text ?? formula.Latex,
                FigureBlock figure => figure.Caption ?? figure.Description ?? figure.OcrText,
                TableBlock table => table.Caption is { } caption ? $"{caption}\n{table.Html}" : table.Html,
                _ => null,
            };
            if (!string.IsNullOrWhiteSpace(piece))
            {
                text.Append(text.Length == 0 ? string.Empty : "\n\n").Append(piece);
            }
        }

        return text.ToString();
    }

    private Task<Attachment?> FindAsync(AgentId agentId, Guid id, CancellationToken cancellationToken) =>
        context.Attachments.FirstOrDefaultAsync(attachment => attachment.Id == id && attachment.AgentId == agentId && attachment.CreatedBy == workspace.User, cancellationToken);

    private static AttachmentDto Dto(Attachment attachment) => new(attachment.Id, attachment.Name, attachment.MediaType, attachment.SizeBytes, attachment.Session, attachment.CreatedAt, attachment.ExpiresAt);
}

/// <summary>A stream that refuses to be read past a length, counting what it read.</summary>
internal sealed class LimitedStream(Stream inner, long limit) : Stream
{
    public long BytesRead { get; private set; }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => BytesRead; set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Count(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int Count(int read)
    {
        BytesRead += read;
        return BytesRead > limit ? throw new TooLongException() : read;
    }

    /// <summary>The stream was longer than its limit.</summary>
    public sealed class TooLongException : IOException
    {
        public TooLongException()
            : base("The stream is longer than its limit.")
        {
        }

        public TooLongException(string message)
            : base(message)
        {
        }

        public TooLongException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}

/// <summary>
/// Records a run that ended in its session (<see cref="AgentRuns.RecordAsync"/>), for the runs whose client was not
/// there when they ended. It reacts to <see cref="RunCompleted"/> of agent runs.
/// </summary>
internal sealed class RunCompletedRecorder(AgentRuns runs) : IIntegrationEventHandler<RunCompleted>
{
    /// <summary>The consumer's name, which its inbox records and its bus subscription carry.</summary>
    public const string Consumer = "agents.run_completed";

    public async Task<Result> HandleAsync(RunCompleted integrationEvent, IntegrationEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (integrationEvent.Kind == PrismRag.Abstractions.Agents.RunKind.Agent)
        {
            await runs.RecordAsync(integrationEvent.Run, cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }
}

/// <summary>
/// The retention of agent runs (WP-6.4): the runs that ended longer ago than <see cref="AgentsOptions.RunRetention"/>,
/// with their events, go; so do the attachments no run took that expired, with their files.
/// </summary>
internal sealed partial class RunHistoryRetentionJob(IServiceScopeFactory scopes, SystemScope systemScope, IOptions<AgentsOptions> options, TimeProvider timeProvider, ILogger<RunHistoryRetentionJob> logger, RoleGate? gate = null) : BackgroundService
{
    /// <summary>Removes what is past its retention, once; returns the runs and attachments removed.</summary>
    public async Task<(int Runs, int Attachments)> SweepAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        using (systemScope.Begin("agent run and attachment retention"))
        {
            await using var scope = scopes.CreateAsyncScope();
            var queries = scope.ServiceProvider.GetRequiredService<IRunQueries>();
            var removedRuns = 0;
            while (await queries.DeleteFinishedAsync(PrismRag.Abstractions.Agents.RunKind.Agent, now - options.Value.RunRetention, 500, cancellationToken).ConfigureAwait(false) is { Count: > 0 } deleted)
            {
                removedRuns += deleted.Count;
            }

            var context = scope.ServiceProvider.GetRequiredService<AgentsDbContext>();
            var blobs = scope.ServiceProvider.GetRequiredService<IBlobStore>();
            var expired = await context.Attachments.AcrossWorkspaces().Where(attachment => attachment.ExpiresAt != null && attachment.ExpiresAt < now).Take(500).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var attachment in expired)
            {
                await blobs.DeleteAsync(BlobKey.Parse(attachment.BlobKey), cancellationToken).ConfigureAwait(false);
            }

            context.Attachments.RemoveRange(expired);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return (removedRuns, expired.Count);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The hosts that run the workflows keep them tidy, as they expire the suspended ones.
        if (gate?.IsEnabled(HostRoles.Runs) != true)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var (runs, attachments) = await SweepAsync(stoppingToken).ConfigureAwait(false);
                LogSwept(logger, runs, attachments);
            }
            catch (Exception exception) when (exception is DbUpdateException or InvalidOperationException or Npgsql.NpgsqlException or IOException)
            {
                LogFailed(logger, exception);
            }

            await Task.Delay(options.Value.RetentionInterval, timeProvider, stoppingToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Removed {Runs} agent run(s) and {Attachments} attachment(s) past their retention")]
    private static partial void LogSwept(ILogger logger, int runs, int attachments);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The retention of agent runs failed; it is tried again later")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
