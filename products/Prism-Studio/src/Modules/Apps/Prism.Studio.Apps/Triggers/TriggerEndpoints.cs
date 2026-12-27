using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel.Paging;

namespace Prism.Studio.Apps.Triggers;

/// <summary>The routes of triggers (T9.4; design 08, section 2.4): an app's schedules, its webhook and its event; the calls of webhooks, outside the
/// workspace's prefix; and the workspace's outbound webhooks (design 08, section 2.5).</summary>
public sealed class TriggerEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var apps = endpoints.MapWorkspaceGroup("apps", "Apps");
        apps.MapGet("/{app}/schedules", async (ScheduleService schedules, string app, CancellationToken ct) => (await schedules.ListAsync(app, ct)).ToHttpResult())
            .WithName("ListSchedules").WithSummary("An app's schedules, oldest first, each with its next due time and how its last runs went.")
            .Produces<Page<ScheduleView>>().ProducesProblem(StatusCodes.Status404NotFound);
        apps.MapPost("/{app}/schedules", async (ScheduleService schedules, string app, [FromBody] ScheduleBody? body, CancellationToken ct) =>
            {
                var made = await schedules.CreateAsync(app, body, ct);
                return made.IsSuccess ? Results.Created($"schedules/{made.Value!.Id}", made.Value) : made.Error!.ToProblem();
            })
            .WithName("CreateSchedule").WithSummary("Makes a schedule for an app of kind schedule: five cron fields read in a time zone, the run's input and what a missed time becomes.")
            .Produces<ScheduleView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        apps.MapPatch("/{app}/schedules/{schedule:guid}", async (ScheduleService schedules, string app, Guid schedule, [FromBody] ScheduleBody? body, CancellationToken ct) =>
                (await schedules.UpdateAsync(app, schedule, body, ct)).ToHttpResult())
            .WithName("UpdateSchedule").WithSummary("Changes a schedule; what the body leaves out stays. Enabling it again clears its failures.")
            .Produces<ScheduleView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        apps.MapDelete("/{app}/schedules/{schedule:guid}", async (ScheduleService schedules, string app, Guid schedule, CancellationToken ct) =>
            {
                var deleted = await schedules.DeleteAsync(app, schedule, ct);
                return deleted.IsSuccess ? Results.NoContent() : deleted.Error!.ToProblem();
            })
            .WithName("DeleteSchedule").WithSummary("Deletes a schedule.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        apps.MapGet("/{app}/webhook", async (WebhookService webhooks, string app, CancellationToken ct) => (await webhooks.GetAsync(app, ct)).ToHttpResult())
            .WithName("GetWebhook").WithSummary("An app's webhook: its address with the token cut, its security, what it takes and how it answers.")
            .Produces<WebhookView>().ProducesProblem(StatusCodes.Status404NotFound);
        apps.MapPut("/{app}/webhook", async (WebhookService webhooks, string app, [FromBody] WebhookBody? body, CancellationToken ct) =>
            {
                var put = await webhooks.PutAsync(app, body, ct);
                if (!put.IsSuccess)
                {
                    return put.Error!.ToProblem();
                }

                return put.Value.Created ? Results.Json(put.Value.View, statusCode: StatusCodes.Status201Created) : Results.Ok(put.Value.View);
            })
            .WithName("PutWebhook").WithSummary("Makes an app's webhook, answering with its whole address and its secret once (201); or changes it (200).")
            .Produces<WebhookCredentialsView>().Produces<WebhookCredentialsView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        apps.MapDelete("/{app}/webhook", async (WebhookService webhooks, string app, CancellationToken ct) =>
            {
                var deleted = await webhooks.DeleteAsync(app, ct);
                return deleted.IsSuccess ? Results.NoContent() : deleted.Error!.ToProblem();
            })
            .WithName("DeleteWebhook").WithSummary("Deletes an app's webhook and its secrets; its address answers as an unknown one from then on.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        apps.MapPost("/{app}/webhook:rotate", async (WebhookService webhooks, string app, [FromBody] RotateBody? body, CancellationToken ct) =>
                (await webhooks.RotateAsync(app, body, ct)).ToHttpResult())
            .WithName("RotateWebhookSecret").WithSummary("Makes the webhook a new secret, shown once; the one before it is accepted for the overlap.")
            .Produces<WebhookCredentialsView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        apps.MapGet("/{app}/webhook/calls", async (WebhookService webhooks, string app, int? limit, CancellationToken ct) =>
                (await webhooks.CallsAsync(app, Math.Clamp(limit ?? 50, 1, 500), ct)).ToHttpResult())
            .WithName("ListWebhookCalls").WithSummary("The webhook's latest calls, newest first: when, from where, how they were answered and the run each started.")
            .Produces<Page<WebhookCallView>>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        apps.MapGet("/{app}/event", async (EventTriggerService events, string app, CancellationToken ct) => (await events.GetAsync(app, ct)).ToHttpResult())
            .WithName("GetEventTrigger").WithSummary("The topic of domain events an app of a flow starts on.")
            .Produces<EventTriggerView>().ProducesProblem(StatusCodes.Status404NotFound);
        apps.MapPut("/{app}/event", async (EventTriggerService events, string app, [FromBody] EventTriggerBody? body, CancellationToken ct) =>
                (await events.SetAsync(app, body, ct)).ToHttpResult())
            .WithName("SetEventTrigger").WithSummary("Sets the topic an app of a flow starts on, or clears it; each event starts one run.")
            .Produces<EventTriggerView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        var subscriptions = endpoints.MapWorkspaceGroup("webhook-subscriptions", "Operate");
        subscriptions.MapGet("/", async (WebhookSubscriptionService service, CancellationToken ct) => (await service.ListAsync(ct)).ToHttpResult())
            .WithName("ListWebhookSubscriptions").WithSummary("The workspace's outbound webhooks.")
            .Produces<Page<WebhookSubscriptionView>>().ProducesProblem(StatusCodes.Status403Forbidden);
        subscriptions.MapPost("/", async (WebhookSubscriptionService service, [FromBody] WebhookSubscriptionBody? body, CancellationToken ct) =>
            {
                var made = await service.CreateAsync(body, ct);
                return made.IsSuccess ? Results.Created($"webhook-subscriptions/{made.Value!.Id}", made.Value) : made.Error!.ToProblem();
            })
            .WithName("CreateWebhookSubscription").WithSummary("Makes an outbound webhook for some of Studio's events, answering with its signing secret once.")
            .Produces<WebhookSubscriptionView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
        subscriptions.MapGet("/{id:guid}", async (WebhookSubscriptionService service, Guid id, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .WithName("GetWebhookSubscription").WithSummary("An outbound webhook.")
            .Produces<WebhookSubscriptionView>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        subscriptions.MapPatch("/{id:guid}", async (WebhookSubscriptionService service, Guid id, [FromBody] WebhookSubscriptionBody? body, CancellationToken ct) =>
                (await service.UpdateAsync(id, body, ct)).ToHttpResult())
            .WithName("UpdateWebhookSubscription").WithSummary("Changes an outbound webhook; what the body leaves out stays.")
            .Produces<WebhookSubscriptionView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        subscriptions.MapDelete("/{id:guid}", async (WebhookSubscriptionService service, Guid id, CancellationToken ct) =>
            {
                var deleted = await service.DeleteAsync(id, ct);
                return deleted.IsSuccess ? Results.NoContent() : deleted.Error!.ToProblem();
            })
            .WithName("DeleteWebhookSubscription").WithSummary("Deletes an outbound webhook, its secrets and its deliveries.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        subscriptions.MapPost("/{id:guid}:rotate", async (WebhookSubscriptionService service, Guid id, [FromBody] RotateBody? body, CancellationToken ct) =>
                (await service.RotateAsync(id, body, ct)).ToHttpResult())
            .WithName("RotateWebhookSubscriptionSecret").WithSummary("Makes an outbound webhook a new signing secret, shown once; both sign each delivery for the overlap.")
            .Produces<WebhookSubscriptionView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        subscriptions.MapGet("/{id:guid}/deliveries", async (WebhookSubscriptionService service, Guid id, int? limit, CancellationToken ct) =>
                (await service.DeliveriesAsync(id, Math.Clamp(limit ?? 50, 1, 500), ct)).ToHttpResult())
            .WithName("ListWebhookDeliveries").WithSummary("An outbound webhook's deliveries, newest first, each with every attempt.")
            .Produces<Page<WebhookDeliveryView>>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        // The calls of webhooks: outside the workspace's prefix and any session (design 08, section 2.4). Each method a webhook may take is routed
        // here; the webhook's own list decides.
        var hooks = endpoints.MapApiGroup("hooks/apps", "Hooks");
        foreach (var method in new[] { "POST", "PUT", "PATCH", "DELETE", "GET" })
        {
            var call = hooks.MapMethods("/{token}", [method], (WebhookCalls calls, string token, HttpContext http, CancellationToken ct) => calls.HandleAsync(http, token, ct))
                .WithName(method == "POST" ? "CallWebhook" : "CallWebhook" + method[0] + method[1..].ToLowerInvariant())
                .WithSummary($"A call of an app's webhook by another system with {method}: checked by the webhook's security, it starts a run as the app and answers 202 with the run, or 200 with its result.");
            if (method is "POST" or "PUT" or "PATCH")
            {
                call.Accepts<object>("application/json", "text/plain");
            }

            call.Produces<WebhookAccepted>(StatusCodes.Status202Accepted).Produces<WebhookResult>().ProducesProblem(StatusCodes.Status401Unauthorized)
                .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status405MethodNotAllowed)
                .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status413PayloadTooLarge);
        }
    }
}

/// <summary>The registration of triggers (T9.4).</summary>
public static class TriggersServiceCollectionExtensions
{
    /// <summary>Adds the routes of schedules, webhooks, events and outbound webhooks, the handler that turns Studio's events into deliveries, and what a
    /// followed run tells the triggers. For the host that serves Studio's API.</summary>
    public static IServiceCollection AddPrismStudioTriggers(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<ScheduleService>();
        services.TryAddScoped<WebhookService>();
        services.TryAddScoped<EventTriggerService>();
        services.TryAddScoped<WebhookSubscriptionService>();
        services.TryAddSingleton<WebhookCalls>();
        services.TryAddSingleton<ScheduleDispatcher>();
        services.TryAddSingleton<ScheduleRuns>();
        services.TryAddSingleton<TriggerRetention>();
        services.TryAddSingleton<OutboundWebhookDelivery>();
        services.TryAddSingleton<IWebhookTransport>(sp => new GuardedWebhookTransport(sp.GetService<Infrastructure.Http.GuardedHttpClientFactory>(),
            sp.GetService<Infrastructure.Http.OutboundHttpOptions>()));
        services.TryAddSingleton<TriggerOutcomes>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Following.IRunSignals, TriggerOutcomes>(sp => sp.GetRequiredService<TriggerOutcomes>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Infrastructure.Messaging.IIntegrationEventHandler, OutboundWebhookHandler>());
        services.AddEndpointModule<TriggerEndpoints>();
        return services;
    }

    /// <summary>Adds the triggers' background work, for the apps role: the dispatch of schedules and their runs, the event triggers' subscriptions, and
    /// the delivery of outbound webhooks.</summary>
    public static IServiceCollection AddPrismStudioTriggerWork(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddPrismStudioTriggers();
        services.TryAddSingleton<EventTriggers>();
        services.AddHostedService<TriggerWorkService>();
        services.AddHostedService(sp => sp.GetRequiredService<EventTriggers>());
        services.AddHostedService<OutboundWebhookService>();
        return services;
    }
}
