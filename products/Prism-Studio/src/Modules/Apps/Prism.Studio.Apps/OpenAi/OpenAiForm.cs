using Prism.Studio.Apps.Chat;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Management;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.OpenAi;

/// <summary>A run the OpenAI form started: its app and the run.</summary>
/// <param name="App">The app.</param>
/// <param name="Run">The run.</param>
public sealed record OpenAiStarted(App App, StartedRun Run);

/// <summary>The OpenAI form on the app runner (T9.5; L07, section 9): a request names an app as <c>app/&lt;slug&gt;</c>, and its turn is a run of
/// that app's live version, started as any API call starts one. With no <c>session</c>, the earlier messages are the turn's history and no
/// session is created; <c>session</c> continues one of the caller's, or <c>new</c> starts one. <c>user</c> is the visitor, whose sessions are
/// theirs alone. The last user message's images and files become attachments within the app's rules, bound to the run's session.</summary>
public sealed class OpenAiForm(IWorkspaceContext workspace, IAppRunner runner, IAppStore apps, IAttachmentStore attachments, StudioDataSource source, TimeProvider time,
    IPermissionService? permissions = null)
{
    /// <summary>The caller of a request: a key as itself, with <c>user</c> as its visitor; a member's development key as the member.</summary>
    public Caller CallerOf(string? user)
    {
        var caller = ChatRoutes.CallerOf(workspace);
        return caller.Kind == CallerKind.ApiKey && user is { Length: > 0 } ? caller with { Visitor = user } : caller;
    }

    /// <summary>Starts the run of a request, or refuses: an app the caller may not use is a model that does not exist.</summary>
    public async Task<Result<OpenAiStarted>> StartAsync(OpenAiTurn turn, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(turn);
        var caller = CallerOf(turn.User);
        var app = await apps.FindBySlugAsync(caller.Principal.Workspace, turn.Slug, ct);
        if (app is null || !Serves(app))
        {
            return OpenAiRequests.ModelNotFound(turn.Model);
        }

        var principal = await AppRunner.AuthoriseAsync(caller, app, permissions, ct);
        if (principal.IsFailure)
        {
            return OpenAiRequests.ModelNotFound(turn.Model);
        }

        var files = await AttachAsync(app, AppRunner.PartyOf(caller, principal.Value), turn.Files, ct);
        if (files.IsFailure)
        {
            return files.Error!;
        }

        var session = turn.Session is { } named && named != "new" ? Guid.Parse(named) : (Guid?)null;
        var started = await runner.StartAsync(new AppRunRequest(AppRef.ById(app.Id), caller, new AppInput(turn.Text) { History = turn.History, Attachments = files.Value })
        {
            Session = session,
            Stateless = turn.Session is null,
            Trigger = RunTrigger.Api,
        }, ct);
        if (started.IsFailure)
        {
            return started.Error!.Code == StudioErrors.NotFound && session is null ? OpenAiRequests.ModelNotFound(turn.Model) : started.Error!;
        }

        return new OpenAiStarted(app, started.Value);
    }

    /// <summary>The apps the caller may use through the form (<c>GET /openai/v1/models</c>): enabled, serving a version, of a kind that runs, and
    /// open to the caller: a key sees those open to keys and those its scope names.</summary>
    public async Task<IReadOnlyList<App>> ModelsAsync(CancellationToken ct)
    {
        var caller = CallerOf(null);
        var found = new List<App>();
        string? after = null;
        while (true)
        {
            List<AppRecord> page;
            await using (var tx = await source.BeginForAsync(caller.Principal.Workspace, ct))
            {
                page = await AppRecords.ListAsync(tx, after, ct);
            }

            foreach (var record in page)
            {
                if (Serves(record.App) && (await AppRunner.AuthoriseAsync(caller, record.App, permissions, ct)).IsSuccess)
                {
                    found.Add(record.App);
                }
            }

            if (page.Count < 2000)
            {
                return found;
            }

            after = page[^1].App.Slug;
        }
    }

    /// <summary>One app the caller may use, by its model name; null when there is none.</summary>
    public async Task<App?> ModelAsync(string model, CancellationToken ct)
    {
        var caller = CallerOf(null);
        var app = OpenAiRequests.SlugOf(model) is { } slug ? await apps.FindBySlugAsync(caller.Principal.Workspace, slug, ct) : null;
        return app is not null && Serves(app) && (await AppRunner.AuthoriseAsync(caller, app, permissions, ct)).IsSuccess ? app : null;
    }

    // An app the form runs: enabled, serving a version, and of a kind the runner starts.
    private static bool Serves(App app) =>
        !app.Disabled && !AppKinds.Reserved(app.Kind) && app.Kind != AppKind.Search && (app.LiveVersion is not null || app.Entry().IsSuccess);

    // The last message's files as attachments of the caller's, within the app's rules; the runner binds them to the run's session.
    private async Task<Result<IReadOnlyList<Guid>>> AttachAsync(App app, SessionParty party, IReadOnlyList<OpenAiFile> files, CancellationToken ct)
    {
        if (files.Count == 0)
        {
            return Array.Empty<Guid>();
        }

        var rules = ChatSettings.Of(app).Attachments;
        if (!rules.Enabled)
        {
            return OpenAiRequests.Invalid("messages", "This app takes no files.");
        }

        if (files.Count > rules.MaxFiles)
        {
            return OpenAiRequests.Invalid("messages", $"This app takes at most {rules.MaxFiles} files with a message.");
        }

        foreach (var file in files)
        {
            if (!rules.Allows(file.MediaType))
            {
                return new Error(ChatErrors.AttachmentRefused, $"This app does not take files of the type {file.MediaType}.", ErrorKind.Unprocessable);
            }

            if (file.Content.LongLength > rules.MaxBytes || file.Content.LongLength == 0)
            {
                return new Error(ChatErrors.AttachmentTooLarge, $"A file of this app has 1 to {rules.MaxBytes} bytes.", ErrorKind.TooLarge);
            }
        }

        var ids = new List<Guid>();
        foreach (var file in files)
        {
            var attachment = new ChatAttachment(Guid.CreateVersion7(time.GetUtcNow()), app.Workspace, app.Id, party, file.Name, file.MediaType, file.Content.LongLength,
                PostgreSqlAttachmentStore.HashOf(file.Content))
            { CreatedAt = time.GetUtcNow() };
            await attachments.AddAsync(attachment, file.Content, ct);
            ids.Add(attachment.Id);
        }

        return ids;
    }
}
