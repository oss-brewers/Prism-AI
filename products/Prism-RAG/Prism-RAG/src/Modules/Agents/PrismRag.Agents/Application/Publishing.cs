using PrismRag.Abstractions.Access;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Security;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.Agents.Infrastructure;
using PrismRag.AI.Canvas;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Application;

/// <summary>
/// The calls of agent webhooks (FR-AGT-051): the webhook is found by its agent and path token, the call checked (method,
/// client address, multipart, body size, security, then the body against the schema), the agent's published version run
/// as its owner in a session of the webhook's, and the call logged. A call that fails a check of the security answers
/// 401 with the same body whichever check failed.
/// </summary>
internal sealed partial class WebhookReceiver(IServiceScopeFactory scopes, SystemScope system, WebhookSecurityValidator validator, TimeProvider timeProvider, ILogger<WebhookReceiver> logger)
{
    /// <summary>The largest body any webhook takes.</summary>
    public const long MaximumBody = 10L * 1024 * 1024;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public async Task<IResult> ReceiveAsync(string agentId, string pathToken, HttpContext http, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        var clock = Stopwatch.StartNew();
        if (!AgentId.TryParse(agentId, out var agent) || string.IsNullOrEmpty(pathToken) || pathToken.Length > 64)
        {
            return Unknown();
        }

        AgentWebhook? webhook;
        await using (var lookup = scopes.CreateAsyncScope())
        {
            using (system.Begin("an agent webhook: the webhook a call names, before its workspace is known"))
            {
                webhook = await lookup.ServiceProvider.GetRequiredService<AgentsDbContext>().Webhooks.AsNoTracking().AcrossWorkspaces()
                    .FirstOrDefaultAsync(found => found.AgentId == agent && found.PathToken == pathToken && found.RevokedAt == null, cancellationToken).ConfigureAwait(false);
            }
        }

        if (webhook is null)
        {
            return Unknown();
        }

        using (WorkspaceScope.Begin(webhook.WorkspaceId))
        {
            var method = http.Request.Method.ToUpperInvariant();
            var client = validator.ClientAddress(http.Connection.RemoteIpAddress, http.Request.Headers["X-Forwarded-For"].ToString());
            var source = client?.ToString() ?? "unknown";
            var (result, status, outcome, run) = await HandleAsync(webhook, agent, method, client, http, cancellationToken).ConfigureAwait(false);
            await LogAsync(webhook, method, source, status, outcome, run, clock.ElapsedMilliseconds).ConfigureAwait(false);
            return result;
        }
    }

    private async Task<(IResult Result, int Status, string Outcome, RunId? Run)> HandleAsync(AgentWebhook webhook, AgentId agent, string method, System.Net.IPAddress? client, HttpContext http, CancellationToken cancellationToken)
    {
        var methods = JsonSerializer.Deserialize<string[]>(webhook.Methods) ?? [];
        if (!methods.Contains(method, StringComparer.Ordinal))
        {
            http.Response.Headers.Allow = string.Join(", ", methods);
            return (Problem(StatusCodes.Status405MethodNotAllowed, AgentsErrors.WebhookMethodNotAllowed, $"The webhook takes {string.Join(", ", methods)}."), 405, WebhookOutcomes.Refused, null);
        }

        if (!WebhookSecurityValidator.Admits(JsonSerializer.Deserialize<string[]>(webhook.IpAllowList) ?? [], client))
        {
            LogRefused(logger, webhook.Id, "address");
            return (Unauthorized(), 401, WebhookOutcomes.Unauthorized, null);
        }

        if (http.Request.ContentType?.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase) == true)
        {
            return (Problem(StatusCodes.Status501NotImplemented, AgentsErrors.WebhookMultipartUnsupported, "Webhooks take a JSON body; multipart uploads are not supported."), 501, WebhookOutcomes.Refused, null);
        }

        var body = await ReadAsync(http.Request, webhook.BodyLimitBytes, cancellationToken).ConfigureAwait(false);
        if (body is null)
        {
            return (Error.PayloadTooLarge(AgentsErrors.WebhookPayloadTooLarge, $"The webhook takes a body of at most {webhook.BodyLimitBytes} bytes.").ToProblem(), 413, WebhookOutcomes.Refused, null);
        }

        await using (var checks = scopes.CreateAsyncScope())
        {
            var secret = webhook.SecretRef is { } reference
                ? await checks.ServiceProvider.GetRequiredService<ISecretStore>().RevealAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false)
                : null;
            var security = new WebhookSecurity(webhook.Id, webhook.Security, webhook.Header, webhook.Username, webhook.ToleranceSeconds, webhook.Issuer, webhook.Audience);
            if (validator.Check(security, secret, http.Request.Headers, body) is { } why)
            {
                LogRefused(logger, webhook.Id, why);
                return (Unauthorized(), 401, WebhookOutcomes.Unauthorized, null);
            }
        }

        JsonElement payload;
        try
        {
            payload = body.Length == 0 ? JsonSerializer.SerializeToElement(new { }) : JsonElement.Parse(body).Clone();
        }
        catch (JsonException)
        {
            return (new ValidationError([new("body", "The body is JSON.")], AgentsErrors.WebhookBodyInvalid).ToProblem(), 400, WebhookOutcomes.Invalid, null);
        }

        if (webhook.Schema is { } schema && WebhookSchema.Check(JsonElement.Parse(schema), payload) is { Count: > 0 } failures)
        {
            return (new ValidationError(failures, AgentsErrors.WebhookBodyInvalid).ToProblem(), 400, WebhookOutcomes.Invalid, null);
        }

        return await RunAsync(webhook, agent, payload, http, cancellationToken).ConfigureAwait(false);
    }

    // Starts the run in a scope of its own, which the run's reader keeps until the run rests; the final mode waits for it.
    private async Task<(IResult Result, int Status, string Outcome, RunId? Run)> RunAsync(AgentWebhook webhook, AgentId agent, JsonElement payload, HttpContext http, CancellationToken cancellationToken)
    {
        UserId owner;
        await using (var lookup = scopes.CreateAsyncScope())
        {
            if (await Agents.FindAsync(lookup.ServiceProvider.GetRequiredService<AgentsDbContext>(), agent, cancellationToken).ConfigureAwait(false) is not { } found)
            {
                return (Unknown(), 404, WebhookOutcomes.Failed, null);
            }

            owner = found.OwnerUserId;
        }

        using var asOwner = WorkspaceScope.Begin(webhook.WorkspaceId, owner, WorkspaceRole.Viewer);
        var scope = scopes.CreateAsyncScope();
        var runs = scope.ServiceProvider.GetRequiredService<AgentRuns>();
        // The body is the run's query, as JSON, and Begin's fields are taken from it when it is an object.
        var request = new StartRunRequest { Query = payload.GetRawText(), Inputs = payload.ValueKind == JsonValueKind.Object ? payload : null, Stream = false };
        var started = await runs.StartAsync(webhook.WorkspaceId, agent, request, CancellationToken.None, new RunActor(owner, $"webhook:{webhook.Id:N}", RunTriggers.Webhook)).ConfigureAwait(false);
        if (started.IsFailure)
        {
            await scope.DisposeAsync().ConfigureAwait(false);
            var problem = started.Error.ToProblem();
            return (problem, problem is IStatusCodeHttpResult { StatusCode: { } code } ? code : 400, WebhookOutcomes.Failed, null);
        }

        var run = started.Value.Run;
        var finished = Task.Run(async () =>
        {
            try
            {
                await foreach (var _ in started.Value.Events.ConfigureAwait(false))
                {
                }

                await runs.RecordAsync(run, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                await scope.DisposeAsync().ConfigureAwait(false);
            }
        }, CancellationToken.None);

        http.Response.Headers["X-Run-Id"] = run.ToString();
        if (webhook.ResponseMode == WebhookResponseModes.Final
            && await Task.WhenAny(finished, Task.Delay(TimeSpan.FromSeconds(webhook.FinalTimeoutSeconds), timeProvider, cancellationToken)).ConfigureAwait(false) == finished)
        {
            await using var reading = scopes.CreateAsyncScope();
            var answered = await reading.ServiceProvider.GetRequiredService<AgentRuns>().GetAsync(agent, run, CancellationToken.None).ConfigureAwait(false);
            if (answered.IsSuccess)
            {
                return (Results.Json(answered.Value, _json), 200, WebhookOutcomes.Completed, run);
            }
        }

        return (Results.Json(new { runId = run, status = "accepted" }, _json, statusCode: StatusCodes.Status202Accepted), 202, WebhookOutcomes.Accepted, run);
    }

    // The body to the webhook's limit; null when it is larger.
    private static async Task<byte[]?> ReadAsync(HttpRequest request, int limit, CancellationToken cancellationToken)
    {
        if (request.ContentLength > limit)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return null;
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return buffer.ToArray();
    }

    private async Task LogAsync(AgentWebhook webhook, string method, string source, int status, string outcome, RunId? run, long latency)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AgentsDbContext>();
        context.WebhookCalls.Add(new WebhookCall(webhook.WorkspaceId, webhook.Id, timeProvider.GetUtcNow(), method.Length > 10 ? method[..10] : method, source.Length > 64 ? source[..64] : source, status, outcome, run, latency));
        await context.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private static IResult Problem(int status, string code, string detail) =>
        Results.Problem(statusCode: status, title: ReasonPhrases(status), detail: detail, extensions: new Dictionary<string, object?> { ["code"] = code });

    private static string ReasonPhrases(int status) => Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(status);

    private static IResult Unknown() => Error.NotFound(AgentsErrors.WebhookNotFound, "There is no webhook at this address.").ToProblem();

    private static IResult Unauthorized() => Error.Unauthenticated(AgentsErrors.WebhookUnauthorized, "The call was not authorised.").ToProblem();

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "A call of the webhook {Webhook} failed its check of {Check}.")]
    private static partial void LogRefused(ILogger logger, Guid webhook, string check);
}

/// <summary>
/// How an agent is published for the public (FR-AGT-053, FR-ID-031): its public flag, its input form, and the embed
/// tokens that open it; and the public routes an embed token opens on it, where runs are the owner's in a session of the
/// token's.
/// </summary>
internal sealed class Publishing(AgentsDbContext context, IWorkspaceContext workspace, IEmbedTokens tokens, TimeProvider timeProvider)
{
    public const string Kind = "agent";

    private static readonly JsonSerializerOptions _web = new(JsonSerializerDefaults.Web);

    private static readonly Error _notPublic = Error.NotFound(AgentsErrors.NotPublic, "There is no public agent of this id.");

    public async Task<Result<PublishSettingsDto>> GetAsync(AgentId agentId, CancellationToken cancellationToken) =>
        await Agents.FindAsync(context, agentId, cancellationToken).ConfigureAwait(false) is { } agent ? new PublishSettingsDto(agent.IsPublic, agent.ExposeInputs) : Agents.NotFound;

    public async Task<Result<PublishSettingsDto>> SetAsync(AgentId agentId, PublishSettingsDto settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (await Agents.FindAsync(context, agentId, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        if (settings.Public && agent.PublishedVersion is null)
        {
            return Error.Conflict(AgentsErrors.NotPublished, "Publish a version of the agent before opening it to the public.");
        }

        agent.Publishing(settings.Public, settings.ExposeInputs, timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new PublishSettingsDto(agent.IsPublic, agent.ExposeInputs);
    }

    public async Task<Result<IssuedEmbedTokenResponse>> IssueAsync(WorkspaceId workspaceId, AgentId agentId, IssueAgentEmbedTokenRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.User is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "An embed token is issued by a user.");
        }

        if (await Agents.FindAsync(context, agentId, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        if (!agent.IsPublic || agent.PublishedVersion is null)
        {
            return Error.Conflict(AgentsErrors.NotPublic, "Open the agent to the public before issuing embed tokens for it.");
        }

        return await tokens.IssueAsync(user, workspaceId, new IssueEmbedTokenRequest(Kind, agentId.ToString(), request.AllowedOrigins ?? [], request.ExpiresAt), cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result> RevokeAsync(WorkspaceId workspaceId, AgentId agentId, Guid token, CancellationToken cancellationToken)
    {
        if (workspace.User is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "An embed token is revoked by a user.");
        }

        var revoked = await tokens.RevokeAsync(user, workspaceId, Kind, agentId.ToString(), token, cancellationToken).ConfigureAwait(false);
        return revoked.IsFailure ? revoked.Error : Result.Success();
    }

    /// <summary>The public agent an embed token opens: published, public, and the one it names.</summary>
    public async Task<Result<(Agent Agent, RunActor Actor)>> OpenAsync(EmbedGrant? grant, string agentId, CancellationToken cancellationToken)
    {
        // No grant (a token missing, unknown, revoked, expired or used from an origin it does not allow) opens nothing, as
        // the other public routes answer: whether the agent exists is not said.
        if (grant is null || !grant.Opens(Kind, agentId) || !AgentId.TryParse(agentId, out var id)
            || await Agents.FindAsync(context, id, cancellationToken).ConfigureAwait(false) is not { IsPublic: true, PublishedVersion: not null } agent)
        {
            return _notPublic;
        }

        return (agent, new RunActor(agent.OwnerUserId, $"embed:{grant.TokenId:N}", RunTriggers.Embed));
    }

    public async Task<PublicAgentDto> DescribeAsync(Agent agent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(agent);
        JsonElement? inputs = null;
        if (agent.ExposeInputs && await Agents.FindVersionAsync(context, agent.Id, agent.PublishedVersion!.Value, cancellationToken).ConfigureAwait(false) is { } version)
        {
            inputs = JsonSerializer.SerializeToElement(BeginInputForm.Fields(CanvasSerializer.Deserialize(version.Definition)), _web);
        }

        return new PublicAgentDto(agent.Id, agent.Name, agent.Description, agent.Kind, inputs);
    }
}
