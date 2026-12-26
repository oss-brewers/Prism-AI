using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Connectors.Contracts;
using PrismRag.Connectors.Domain;
using PrismRag.Connectors.Infrastructure;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;

namespace PrismRag.Connectors.Application;

/// <summary>
/// The OAuth flow of a connector that signs in with it (FR-CON-002; design document 05, section 14): the authorisation
/// code flow with a random state and a proof key (PKCE), the callback that exchanges the code through the connector, the
/// tokens kept in the secret store, and their renewal before they expire and when the source refuses them, one renewal
/// at a time under a lock of the data source's row. A grant the source revoked marks the source as needing its owner to
/// sign in again. The connector exchanges and renews: it returns the token material in the credential's secret, which
/// the platform keeps and hands back by reference.
/// </summary>
internal sealed class OAuthFlowService(ConnectorsDbContext context, ConnectorCatalog catalog, DataSourceCredentials credentials, SystemScope system, TimeProvider clock)
{
    /// <summary>How long before a token expires it is renewed.</summary>
    public static readonly TimeSpan RenewalMargin = TimeSpan.FromMinutes(5);

    /// <summary>The settings field that holds the client id the source registered the platform under.</summary>
    public const string ClientIdSetting = "clientId";

    private static readonly Error _invalid = Error.Validation(ConnectorErrors.OAuthInvalid, "The sign-in is not waiting, has expired, or its answer did not match. Start it again.");

    /// <summary>The source's consent page for a data source, with a new state and proof key.</summary>
    public async Task<Result<OAuthStartResponse>> StartAsync(Guid id, Uri callbackBase, Uri? returnUrl, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(callbackBase);
        if (await context.DataSources.FirstOrDefaultAsync(source => source.Id == id, cancellationToken).ConfigureAwait(false) is not { } source)
        {
            return DataSources.NotFound;
        }

        if (catalog.Find(source.ConnectorId) is not IOAuthConnector oauth)
        {
            return new ValidationError([new("connectorId", "The data source's connector does not sign in with OAuth.")], ConnectorErrors.DataSourceInvalid);
        }

        // The browser returns to a page of the web client only, never to an address elsewhere.
        if (returnUrl is not null && ReturnPath(returnUrl) is null)
        {
            return new ValidationError([new("returnUrl", "Return to a path of the web client, such as /settings/data-sources.")], ConnectorErrors.OAuthInvalid);
        }

        if (!source.Settings.TryGetProperty(ClientIdSetting, out var client) || client.GetString() is not { Length: > 0 } clientId)
        {
            return new ValidationError([new($"settings.{ClientIdSetting}", "Give the client id the source registered the platform under.")], ConnectorErrors.DataSourceInvalid);
        }

        var state = Random(32);
        var verifier = Random(64);
        var redirect = new Uri(callbackBase, $"api/v1/oauth/callback/{Uri.EscapeDataString(source.ConnectorId)}");
        var query = new List<KeyValuePair<string, string>>
        {
            new("response_type", "code"),
            new("client_id", clientId),
            new("redirect_uri", redirect.AbsoluteUri),
            new("state", state),
        };
        if (oauth.OAuth.Scopes.Count > 0)
        {
            query.Add(new("scope", string.Join(' ', oauth.OAuth.Scopes)));
        }

        if (oauth.OAuth.UsesPkce)
        {
            query.Add(new("code_challenge", Challenge(verifier)));
            query.Add(new("code_challenge_method", "S256"));
        }

        var endpoint = oauth.OAuth.AuthorizationEndpoint.AbsoluteUri;
        var url = new Uri(endpoint + (endpoint.Contains('?', StringComparison.Ordinal) ? "&" : "?") + string.Join('&', query.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}")));
        source.BeginOAuth(new OAuthPending(state, verifier, redirect, returnUrl is null ? null : ReturnPath(returnUrl), clock.GetUtcNow()), clock.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new OAuthStartResponse(url);
    }

    /// <summary>
    /// The source's answer: the flow its state names, if it waits, is completed by exchanging the code through the
    /// connector and keeping the tokens. Returns where the browser goes next.
    /// </summary>
    public async Task<Result<Uri>> CallbackAsync(string connectorId, string? code, string? state, string? error, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(state))
        {
            return _invalid;
        }

        // The callback carries no workspace: the state finds the flow wherever it is, then the work runs in its workspace.
        DataSource? found;
        using (system.Begin("An OAuth callback names its data source by the state only."))
        {
            found = await context.DataSources.AsNoTracking().AcrossWorkspaces().Where(source => source.ConnectorId == connectorId && source.OAuthPending != null)
                .ToListAsync(cancellationToken).ConfigureAwait(false) is var waiting
                ? waiting.FirstOrDefault(source => source.OAuthPending is { } pending && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(pending.State), Encoding.UTF8.GetBytes(state)))
                : null;
        }

        if (found?.OAuthPending is not { } flow || clock.GetUtcNow() - flow.StartedAt > DataSource.OAuthLifetime)
        {
            return _invalid;
        }

        using (WorkspaceScope.Begin(found.WorkspaceId))
        {
            var source = await context.DataSources.FirstAsync(candidate => candidate.Id == found.Id, cancellationToken).ConfigureAwait(false);
            var back = flow.ReturnUrl ?? new Uri($"/settings/data-sources/{source.Id}", UriKind.Relative);
            if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code))
            {
                source.EndOAuth(clock.GetUtcNow());
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return Error.Validation(ConnectorErrors.OAuthInvalid, $"The source did not give consent: {error ?? "no code"}.");
            }

            if (catalog.Find(source.ConnectorId) is not IOAuthConnector oauth)
            {
                return _invalid;
            }

            ConnectorCredential credential;
            try
            {
                credential = await oauth.ExchangeAsync(new OAuthCallback(code, flow.RedirectUri) { CodeVerifier = flow.CodeVerifier, Config = source.Config() }, cancellationToken).ConfigureAwait(false);
            }
            catch (AuthenticationPortException failure)
            {
                // A code is good once: the flow ends, and the user starts it again.
                source.EndOAuth(clock.GetUtcNow());
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return Error.Validation(ConnectorErrors.OAuthInvalid, $"The source refused the code: {failure.Message}");
            }
            catch (PortException failure)
            {
                return Error.DependencyFailed(ConnectorErrors.OAuthInvalid, $"The source did not exchange the code: {failure.Message}");
            }

            await KeepAsync(source, credential, cancellationToken).ConfigureAwait(false);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return back;
        }
    }

    /// <summary>
    /// The data source with a credential fit to use: an OAuth token within the renewal margin of its expiry, or refused
    /// by the source when <paramref name="refused"/>, is renewed first, by one caller at a time; the others find it
    /// renewed. A grant the source revoked marks the source as needing authorisation.
    /// </summary>
    public async Task<Result<DataSource>> EnsureFreshAsync(Guid id, bool refused, CancellationToken cancellationToken)
    {
        var source = await context.DataSources.AsNoTracking().FirstOrDefaultAsync(candidate => candidate.Id == id, cancellationToken).ConfigureAwait(false);
        if (source is null)
        {
            return DataSources.NotFound;
        }

        if (!NeedsRenewal(source, refused) || catalog.Find(source.ConnectorId) is not IOAuthConnector oauth)
        {
            return source;
        }

        var seen = source.CredentialExpiresAt;
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var locked = await context.DataSources.FromSql($"SELECT *, xmin FROM data_sources WHERE id = {id} FOR UPDATE").FirstAsync(cancellationToken).ConfigureAwait(false);

        // Another caller renewed it while this one waited for the lock: its token is used.
        if (locked.CredentialExpiresAt != seen && !NeedsRenewal(locked, refused: false))
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return locked;
        }

        try
        {
            var renewed = await oauth.RefreshAsync(locked.Credential()!, cancellationToken).ConfigureAwait(false);
            await KeepAsync(locked, renewed, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthenticationPortException)
        {
            locked.RequireAuthorization(clock.GetUtcNow());
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Error.Unprocessable(ConnectorErrors.AuthorizationRequired, "The source revoked the sign-in; the data source's owner must sign in again.");
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return locked;
    }

    /// <summary>The challenge of a proof key: its SHA-256, base64url-encoded.</summary>
    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    /// <summary>
    /// A return address as a path of the web client, or null when it leads elsewhere. The text is read as it was given:
    /// a path deserialises as a file address on some platforms.
    /// </summary>
    public static Uri? ReturnPath(Uri returnUrl)
    {
        ArgumentNullException.ThrowIfNull(returnUrl);
        var text = returnUrl.OriginalString;
        return text.StartsWith('/', StringComparison.Ordinal) && !text.StartsWith("//", StringComparison.Ordinal) && !text.StartsWith("/\\", StringComparison.Ordinal) && !text.Contains(':', StringComparison.Ordinal)
            ? new Uri(text, UriKind.Relative)
            : null;
    }

    private bool NeedsRenewal(DataSource source, bool refused) =>
        source.AuthMethod == "oauth" && source.SecretRef is not null
        && (refused || (source.CredentialExpiresAt is { } expires && expires - RenewalMargin <= clock.GetUtcNow()));

    private static string Random(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // The token material the connector returned is kept in the secret store; the data source keeps its reference.
    private async Task KeepAsync(DataSource source, ConnectorCredential credential, CancellationToken cancellationToken)
    {
        var reference = await credentials.StoreAsync(source, credential.Secret.Value, cancellationToken).ConfigureAwait(false);
        source.KeepCredential(ConnectorAuthMethod.OAuth, reference.Value, credential.ExpiresAt, credential.Account, clock.GetUtcNow());
    }
}
