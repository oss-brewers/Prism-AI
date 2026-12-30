namespace Prism.Studio;

/// <summary>Studio's error codes (L09, section 6). A code is stable once published; a client decides by code and retryable flag, never by
/// status or text. Each factory gives the code its kind and whether a retry can succeed.</summary>
public static class StudioErrors
{
#pragma warning disable CS1591 // The codes are the documentation: L09, section 6, says when each is raised.
    public const string AuthRequired = "studio.auth.required";
    public const string AuthMfaRequired = "studio.auth.mfa_required";
    public const string AuthForbidden = "studio.auth.forbidden";
    public const string AuthComponentRefused = "studio.auth.component_refused";
    public const string WorkspaceNotActive = "studio.workspace.not_active";
    public const string WorkspaceLastOwner = "studio.workspace.last_owner";
    public const string WorkspaceSecondFactorRequired = "studio.workspace.second_factor_required";
    public const string InvitationInvalid = "studio.invitation.invalid";
    public const string NotFound = "studio.not_found";
    public const string DesignDraftChanged = "studio.design.draft_changed";
    public const string DesignLocked = "studio.design.locked";
    public const string DesignInvalid = "studio.design.invalid";
    public const string DesignTooLarge = "studio.design.too_large";
    public const string DesignUnreadable = "studio.design.unreadable";
    public const string PublishUnresolved = "studio.publish.unresolved";
    public const string PublishConflict = "studio.publish.conflict";
    public const string PublishArtefactCollision = "studio.publish.artefact_collision";
    public const string ContextNotInstalled = "studio.context.not_installed";
    public const string ContextUnavailable = "studio.context.unavailable";
    public const string ContextRejected = "studio.context.rejected";
    public const string CatalogueInUse = "studio.catalogue.in_use";
    public const string CatalogueOutsidePolicy = "studio.catalogue.outside_policy";
    public const string McpToolsChanged = "studio.mcp.tools_changed";
    public const string PolicyExceedsDeployment = "studio.policy.exceeds_deployment";
    public const string PolicyVersionChanged = "studio.policy.version_changed";
    public const string ModelBadTarget = "studio.model.bad_target";
    public const string AppNotLive = "studio.app.not_live";
    public const string AppDisabled = "studio.app.disabled";
    public const string AppGateFailed = "studio.app.gate_failed";
    public const string AppVersionUnknown = "studio.app.version_unknown";
    public const string SessionBusy = "studio.session.busy";
    public const string SessionWaiting = "studio.session.waiting";
    public const string InboxAlreadyDecided = "studio.inbox.already_decided";
    public const string InboxNotAssigned = "studio.inbox.not_assigned";
    public const string RateLimited = "studio.rate_limited";
    public const string PlaneUnavailable = "studio.plane.unavailable";
    public const string PlaneUnsupported = "studio.plane.unsupported";
    public const string PlaneVersionConflict = "studio.plane.version_conflict";
    public const string WebhookSignature = "studio.webhook.signature";
    public const string WebhookReplay = "studio.webhook.replay";
    public const string ImportUnmapped = "studio.import.unmapped";
#pragma warning restore CS1591

    /// <summary>Every code of the catalogue, with its kind and whether it is retryable.</summary>
    public static IReadOnlyDictionary<string, (ErrorKind Kind, bool Retryable)> Catalogue { get; } = new Dictionary<string, (ErrorKind, bool)>(StringComparer.Ordinal)
    {
        [AuthRequired] = (ErrorKind.Unauthenticated, false),
        [AuthMfaRequired] = (ErrorKind.Unauthenticated, false),
        [AuthForbidden] = (ErrorKind.Forbidden, false),
        [AuthComponentRefused] = (ErrorKind.Forbidden, false),
        [WorkspaceNotActive] = (ErrorKind.Conflict, false),
        [WorkspaceLastOwner] = (ErrorKind.Conflict, false),
        [WorkspaceSecondFactorRequired] = (ErrorKind.Forbidden, false),
        [InvitationInvalid] = (ErrorKind.Unprocessable, false),
        [NotFound] = (ErrorKind.NotFound, false),
        [DesignDraftChanged] = (ErrorKind.Conflict, false),
        [DesignLocked] = (ErrorKind.Locked, false),
        [DesignInvalid] = (ErrorKind.Unprocessable, false),
        [DesignTooLarge] = (ErrorKind.TooLarge, false),
        [DesignUnreadable] = (ErrorKind.Unprocessable, false),
        [PublishUnresolved] = (ErrorKind.Unprocessable, false),
        [PublishConflict] = (ErrorKind.Conflict, true),
        [PublishArtefactCollision] = (ErrorKind.Unexpected, false),
        [ContextNotInstalled] = (ErrorKind.Conflict, false),
        [ContextUnavailable] = (ErrorKind.Unavailable, true),
        [ContextRejected] = (ErrorKind.Unprocessable, false),
        [CatalogueInUse] = (ErrorKind.Conflict, false),
        [CatalogueOutsidePolicy] = (ErrorKind.Unprocessable, false),
        [McpToolsChanged] = (ErrorKind.Conflict, false),
        [PolicyExceedsDeployment] = (ErrorKind.Unprocessable, false),
        [PolicyVersionChanged] = (ErrorKind.PreconditionFailed, false),
        [ModelBadTarget] = (ErrorKind.Unprocessable, false),
        [AppNotLive] = (ErrorKind.Conflict, false),
        [AppDisabled] = (ErrorKind.Conflict, false),
        [AppGateFailed] = (ErrorKind.Conflict, false),
        [AppVersionUnknown] = (ErrorKind.Unprocessable, false),
        [SessionBusy] = (ErrorKind.Conflict, true),
        [SessionWaiting] = (ErrorKind.Conflict, false),
        [InboxAlreadyDecided] = (ErrorKind.Conflict, false),
        [InboxNotAssigned] = (ErrorKind.Forbidden, false),
        [RateLimited] = (ErrorKind.Limit, true),
        [PlaneUnavailable] = (ErrorKind.Unavailable, true),
        [PlaneUnsupported] = (ErrorKind.NotSupported, false),
        [PlaneVersionConflict] = (ErrorKind.Conflict, true),
        [WebhookSignature] = (ErrorKind.Unauthenticated, false),
        [WebhookReplay] = (ErrorKind.Conflict, false),
        [ImportUnmapped] = (ErrorKind.Unprocessable, false),
    };

    /// <summary>An error of the catalogue, with its kind and retryable flag.</summary>
    /// <exception cref="ArgumentException">The code is not in the catalogue.</exception>
    public static Error Create(string code, string message) =>
        Catalogue.TryGetValue(code, out var entry)
            ? new Error(code, message, entry.Kind) { Retryable = entry.Retryable }
            : throw new ArgumentException($"'{code}' is not a code of Studio's catalogue.", nameof(code));

    /// <summary>The HTTP status of a kind (L09, section 6).</summary>
    public static int StatusOf(ErrorKind kind) => kind switch
    {
        ErrorKind.Validation => 400,
        ErrorKind.Unauthenticated => 401,
        ErrorKind.Forbidden => 403,
        ErrorKind.NotFound => 404,
        ErrorKind.Conflict => 409,
        ErrorKind.PreconditionFailed => 412,
        ErrorKind.TooLarge => 413,
        ErrorKind.Unprocessable => 422,
        ErrorKind.Locked => 423,
        ErrorKind.Limit => 429,
        ErrorKind.NotSupported => 501,
        ErrorKind.Unavailable => 503,
        _ => 500,
    };
}
