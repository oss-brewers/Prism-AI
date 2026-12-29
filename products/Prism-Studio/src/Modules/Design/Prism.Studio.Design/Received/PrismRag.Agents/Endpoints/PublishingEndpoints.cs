using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PrismRag.Agents.Application;
using PrismRag.Agents.Contracts;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Endpoints;

/// <summary>
/// The routes of an agent's webhooks, publishing and embed tokens (FR-AGT-051, 053, FR-ID-031): whoever may edit the
/// agent manages them; <c>/api/v1/hooks/agents/{agentId}/{pathToken}</c> takes the webhooks' calls; and
/// <c>/api/v1/public/agents/{agentId}</c> is what an embed token opens: the agent, its runs and their attachments.
/// </summary>
internal sealed class PublishingEndpointModule : IEndpointModule
{
    private const string Kind = AgentsResources.Agent;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var write = AgentsEndpointModule.WriteScope;
        var agents = endpoints.MapApiGroup("agents/{agentId}", "Agents").Protected();
        agents.MapGet("/webhooks", async (string agentId, Webhooks webhooks, HttpContext context) => Results.Ok(await webhooks.ListAsync(Agent(agentId), context.RequestAborted).ConfigureAwait(false)))
            .WithName("ListAgentWebhooks").Produces<IReadOnlyList<WebhookDto>>().RequirePermission(Permission.Edit, write, Kind);
        agents.MapPost("/webhooks", async (string agentId, CreateWebhookRequest request, Webhooks webhooks, IWorkspaceContext workspace, HttpContext context) =>
                (await webhooks.CreateAsync(workspace.Current.GetValueOrDefault(), Agent(agentId), request, context.RequestAborted).ConfigureAwait(false))
                    .Match(made => Results.Created(new Uri($"/api/v1/agents/{agentId}/webhooks/{made.Webhook.Id}", UriKind.Relative), made), error => error.ToProblem()))
            .WithName("CreateAgentWebhook").Produces<WebhookSecretDto>(StatusCodes.Status201Created).RequirePermission(Permission.Edit, write, Kind).Audited("agent_webhook.create", "agent_webhook");
        agents.MapGet("/webhooks/{webhookId:guid}", async (string agentId, Guid webhookId, Webhooks webhooks, HttpContext context) =>
                (await webhooks.GetAsync(Agent(agentId), webhookId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetAgentWebhook").Produces<WebhookDto>().RequirePermission(Permission.Edit, write, Kind);
        agents.MapPatch("/webhooks/{webhookId:guid}", async (string agentId, Guid webhookId, UpdateWebhookRequest request, Webhooks webhooks, HttpContext context) =>
                (await webhooks.UpdateAsync(Agent(agentId), webhookId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("UpdateAgentWebhook").Produces<WebhookDto>().RequirePermission(Permission.Edit, write, Kind).Audited("agent_webhook.update", "agent_webhook", "webhookId");
        agents.MapDelete("/webhooks/{webhookId:guid}", async (string agentId, Guid webhookId, Webhooks webhooks, HttpContext context) =>
                (await webhooks.RevokeAsync(Agent(agentId), webhookId, context.RequestAborted).ConfigureAwait(false)).Match(() => Results.NoContent(), error => error.ToProblem()))
            .WithName("RevokeAgentWebhook").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.Edit, write, Kind).Audited("agent_webhook.revoke", "agent_webhook", "webhookId");
        agents.MapPost("/webhooks/{webhookId:guid}:rotate", async (string agentId, Guid webhookId, Webhooks webhooks, IWorkspaceContext workspace, HttpContext context) =>
                (await webhooks.RotateAsync(workspace.Current.GetValueOrDefault(), Agent(agentId), webhookId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("RotateAgentWebhook").Produces<WebhookSecretDto>().RequirePermission(Permission.Edit, write, Kind).Audited("agent_webhook.rotate", "agent_webhook", "webhookId");
        agents.MapGet("/webhooks/{webhookId:guid}/calls", async (string agentId, Guid webhookId, int? limit, Webhooks webhooks, HttpContext context) =>
                (await webhooks.CallsAsync(Agent(agentId), webhookId, limit ?? 100, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("ListAgentWebhookCalls").Produces<IReadOnlyList<WebhookCallDto>>().RequirePermission(Permission.Edit, write, Kind);

        // Schedules (FR-AGT-052): whoever may edit the agent manages them; the scheduler role runs them.
        agents.MapGet("/schedules", async (string agentId, AgentSchedules schedules, HttpContext context) => Results.Ok(await schedules.ListAsync(Agent(agentId), context.RequestAborted).ConfigureAwait(false)))
            .WithName("ListAgentSchedules").Produces<IReadOnlyList<AgentScheduleDto>>().RequirePermission(Permission.Edit, write, Kind);
        agents.MapPost("/schedules", async (string agentId, AgentScheduleRequest request, AgentSchedules schedules, HttpContext context) =>
                (await schedules.CreateAsync(Agent(agentId), request, context.RequestAborted).ConfigureAwait(false))
                    .Match(made => Results.Created(new Uri($"/api/v1/agents/{agentId}/schedules/{made.Id}", UriKind.Relative), made), error => error.ToProblem()))
            .WithName("CreateAgentSchedule").Produces<AgentScheduleDto>(StatusCodes.Status201Created).RequirePermission(Permission.Edit, write, Kind).Audited("agent_schedule.create", "agent_schedule");
        agents.MapGet("/schedules/{scheduleId:guid}", async (string agentId, Guid scheduleId, AgentSchedules schedules, HttpContext context) =>
                (await schedules.GetAsync(Agent(agentId), scheduleId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetAgentSchedule").Produces<AgentScheduleDto>().RequirePermission(Permission.Edit, write, Kind);
        agents.MapPut("/schedules/{scheduleId:guid}", async (string agentId, Guid scheduleId, AgentScheduleRequest request, AgentSchedules schedules, HttpContext context) =>
                (await schedules.UpdateAsync(Agent(agentId), scheduleId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("UpdateAgentSchedule").Produces<AgentScheduleDto>().RequirePermission(Permission.Edit, write, Kind).Audited("agent_schedule.update", "agent_schedule", "scheduleId");
        agents.MapDelete("/schedules/{scheduleId:guid}", async (string agentId, Guid scheduleId, AgentSchedules schedules, HttpContext context) =>
                (await schedules.DeleteAsync(Agent(agentId), scheduleId, context.RequestAborted).ConfigureAwait(false)).Match(() => Results.NoContent(), error => error.ToProblem()))
            .WithName("DeleteAgentSchedule").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.Edit, write, Kind).Audited("agent_schedule.delete", "agent_schedule", "scheduleId");

        agents.MapGet("/publishing", async (string agentId, Publishing publishing, HttpContext context) => (await publishing.GetAsync(Agent(agentId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetAgentPublishing").Produces<PublishSettingsDto>().RequirePermission(Permission.Read, AgentsEndpointModule.ReadScope, Kind);
        agents.MapPut("/publishing", async (string agentId, PublishSettingsDto settings, Publishing publishing, HttpContext context) =>
                (await publishing.SetAsync(Agent(agentId), settings, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("SetAgentPublishing").Produces<PublishSettingsDto>().RequirePermission(Permission.Edit, write, Kind).Audited("agent.publishing", "agent", "agentId");
        agents.MapPost("/embed-tokens", async (string agentId, IssueAgentEmbedTokenRequest request, Publishing publishing, IWorkspaceContext workspace, HttpContext context) =>
                (await publishing.IssueAsync(workspace.Current.GetValueOrDefault(), Agent(agentId), request, context.RequestAborted).ConfigureAwait(false))
                    .Match(issued => Results.Created(new Uri($"/api/v1/agents/{agentId}/embed-tokens/{issued.Id}", UriKind.Relative), issued), error => error.ToProblem()))
            .WithName("IssueAgentEmbedToken").Produces<IssuedEmbedTokenResponse>(StatusCodes.Status201Created).RequirePermission(Permission.Edit, write, Kind).Audited("embed_token.issue", "agent", "agentId");
        agents.MapDelete("/embed-tokens/{tokenId:guid}", async (string agentId, Guid tokenId, Publishing publishing, IWorkspaceContext workspace, HttpContext context) =>
                (await publishing.RevokeAsync(workspace.Current.GetValueOrDefault(), Agent(agentId), tokenId, context.RequestAborted).ConfigureAwait(false)).Match(() => Results.NoContent(), error => error.ToProblem()))
            .WithName("RevokeAgentEmbedToken").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.Edit, write, Kind).Audited("embed_token.revoke", "agent", "agentId");

        // The webhooks' calls: no session, no key; the webhook's own security, checked by the receiver.
        var hooks = endpoints.MapApiGroup("hooks/agents", "Agents");
        foreach (var method in new[] { "Get", "Post", "Put", "Patch", "Delete" })
        {
            hooks.MapMethods("/{agentId}/{pathToken}", [method.ToUpperInvariant()], (string agentId, string pathToken, WebhookReceiver receiver, HttpContext context) => receiver.ReceiveAsync(agentId, pathToken, context, context.RequestAborted))
                .WithName("CallAgentWebhook" + method).Produces(StatusCodes.Status202Accepted).Produces<RunDto>()
                .AllowAnonymousBecause("A webhook is called by another system with the webhook's own credential, which the receiver checks.")
                .WithStreamedBody(_ => WebhookReceiver.MaximumBody + 1)
                .InClass(EndpointClass.Webhook);
        }

        // What an embed token opens: the agent it names, published and public, and nothing else.
        var embedded = endpoints.MapApiGroup("public/agents", "Agents").Protected();
        const string Embedded = "An embed token opens it; the handler serves only the published, public agent the token names.";
        embedded.MapGet("/{agentId}", async (string agentId, Publishing publishing, HttpContext context) =>
            {
                var opened = await publishing.OpenAsync(EmbedGrant.Of(context.User), agentId, context.RequestAborted).ConfigureAwait(false);
                return opened.IsFailure ? opened.Error.ToProblem() : Results.Ok(await publishing.DescribeAsync(opened.Value.Agent, context.RequestAborted).ConfigureAwait(false));
            })
            .WithName("GetPublicAgent").Produces<PublicAgentDto>().AllowAnonymousBecause(Embedded);
        embedded.MapPost("/{agentId}/runs", async (string agentId, StartRunRequest request, Publishing publishing, AgentRuns runs, HttpContext context) =>
            {
                var opened = await publishing.OpenAsync(EmbedGrant.Of(context.User), agentId, context.RequestAborted).ConfigureAwait(false);
                if (opened.IsFailure)
                {
                    return opened.Error.ToProblem();
                }

                var (agent, actor) = opened.Value;
                var started = await runs.StartAsync(agent.WorkspaceId, agent.Id, request with { Stream = true }, context.RequestAborted, actor).ConfigureAwait(false);
                if (started.IsFailure)
                {
                    return started.Error.ToProblem();
                }

                context.Response.Headers["X-Run-Id"] = started.Value.Run.ToString();
                context.Response.Headers["X-Session-Id"] = started.Value.Session.ToString();
                await RunEndpointModule.StreamAsync(context, started.Value.Events, context.RequestAborted).ConfigureAwait(false);
                if (!context.RequestAborted.IsCancellationRequested)
                {
                    await runs.RecordAsync(started.Value.Run, CancellationToken.None).ConfigureAwait(false);
                }

                return Results.Empty;
            })
            .WithName("StartPublicAgentRun").Produces<RunEventDto>(StatusCodes.Status200OK, "text/event-stream").AllowAnonymousBecause(Embedded);
        embedded.MapPost("/{agentId}/runs/{runId}/responses", async (string agentId, string runId, RespondToRunRequest request, Publishing publishing, AgentRuns runs, HttpContext context) =>
            {
                var opened = await publishing.OpenAsync(EmbedGrant.Of(context.User), agentId, context.RequestAborted).ConfigureAwait(false);
                if (opened.IsFailure)
                {
                    return opened.Error.ToProblem();
                }

                var run = RunId.TryParse(runId, out var id) ? id : default;
                var resumed = await runs.ReplyAsync(opened.Value.Agent.Id, run, request.RequestId, request.Payload, context.RequestAborted, opened.Value.Actor).ConfigureAwait(false);
                if (resumed.IsFailure)
                {
                    return resumed.Error.ToProblem();
                }

                await RunEndpointModule.StreamAsync(context, resumed.Value, context.RequestAborted).ConfigureAwait(false);
                if (!context.RequestAborted.IsCancellationRequested)
                {
                    await runs.RecordAsync(run, CancellationToken.None).ConfigureAwait(false);
                }

                return Results.Empty;
            })
            .WithName("RespondToPublicAgentRun").Produces<RunEventDto>(StatusCodes.Status200OK, "text/event-stream").AllowAnonymousBecause(Embedded);
        embedded.MapPost("/{agentId}/attachments", async (string agentId, string? name, Publishing publishing, Attachments attachments, HttpContext context) =>
            {
                var opened = await publishing.OpenAsync(EmbedGrant.Of(context.User), agentId, context.RequestAborted).ConfigureAwait(false);
                if (opened.IsFailure)
                {
                    return opened.Error.ToProblem();
                }

                var (agent, actor) = opened.Value;
                var uploaded = await attachments.UploadAsync(agent.WorkspaceId, agent.Id, name ?? string.Empty, context.Request.ContentType, context.Request.Body, context.RequestAborted, actor.User).ConfigureAwait(false);
                return uploaded.Match(attachment => Results.Created(new Uri($"/api/v1/public/agents/{agentId}/attachments/{attachment.Id}", UriKind.Relative), attachment), error => error.ToProblem());
            })
            .WithName("UploadPublicAgentAttachment").Produces<AttachmentDto>(StatusCodes.Status201Created).AllowAnonymousBecause(Embedded)
            .WithStreamedBody(services => services.GetRequiredService<IOptions<AgentsOptions>>().Value.MaximumAttachmentBytes + 1);
    }

    private static AgentId Agent(string agentId) => AgentId.Parse(agentId);
}
