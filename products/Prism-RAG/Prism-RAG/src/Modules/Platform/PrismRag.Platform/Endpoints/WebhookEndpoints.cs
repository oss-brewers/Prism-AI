using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Infrastructure.Api;
using PrismRag.Platform.Application;
using PrismRag.Platform.Contracts;

namespace PrismRag.Platform.Endpoints;

/// <summary>
/// The routes of outbound webhooks (WP-8.9, FR-API-040): a workspace's subscriptions, made, changed and deleted, and their
/// deliveries, listed and delivered again; its owners and admins manage them.
/// </summary>
internal sealed class WebhookEndpointModule : IEndpointModule
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var subscriptions = endpoints.MapApiGroup("webhook-subscriptions", "Webhooks").Protected();
        subscriptions.MapGet("/", async (WebhookService service, HttpContext context) => Results.Ok(await service.ListAsync(context.RequestAborted).ConfigureAwait(false)))
            .WithName("ListWebhookSubscriptions").Produces<IReadOnlyList<WebhookSubscriptionDto>>().RequirePermission(Permission.ManageIntegrations);
        subscriptions.MapPost("/", async (WebhookSubscriptionRequest request, WebhookService service, HttpContext context) =>
                (await service.CreateAsync(request, context.RequestAborted).ConfigureAwait(false))
                    .Match(created => Results.Created(new Uri($"/rag/v1/webhook-subscriptions/{created.Subscription.Id}", UriKind.Relative), created), error => error.ToProblem()))
            .WithName("CreateWebhookSubscription").Produces<CreatedWebhookSubscriptionDto>(StatusCodes.Status201Created)
            .RequirePermission(Permission.ManageIntegrations).Audited("webhook.create", "webhook");
        subscriptions.MapGet("/{subscriptionId:guid}", async (Guid subscriptionId, WebhookService service, HttpContext context) =>
                (await service.GetAsync(subscriptionId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetWebhookSubscription").Produces<WebhookSubscriptionDto>().RequirePermission(Permission.ManageIntegrations);
        subscriptions.MapPut("/{subscriptionId:guid}", async (Guid subscriptionId, WebhookSubscriptionRequest request, WebhookService service, HttpContext context) =>
                (await service.UpdateAsync(subscriptionId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("UpdateWebhookSubscription").Produces<WebhookSubscriptionDto>().RequirePermission(Permission.ManageIntegrations).Audited("webhook.update", "webhook");
        subscriptions.MapDelete("/{subscriptionId:guid}", async (Guid subscriptionId, WebhookService service, HttpContext context) =>
                (await service.DeleteAsync(subscriptionId, context.RequestAborted).ConfigureAwait(false)) is { IsSuccess: true } ? Results.NoContent() : WebhookService.NotFound.ToProblem())
            .WithName("DeleteWebhookSubscription").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.ManageIntegrations).Audited("webhook.delete", "webhook");
        subscriptions.MapGet("/{subscriptionId:guid}/deliveries", async (Guid subscriptionId, WebhookService service, HttpContext context) =>
                (await service.DeliveriesAsync(subscriptionId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("ListWebhookDeliveries").Produces<IReadOnlyList<WebhookDeliveryDto>>().RequirePermission(Permission.ManageIntegrations);
        subscriptions.MapPost("/{subscriptionId:guid}/deliveries/{deliveryId:guid}:redeliver", async (Guid subscriptionId, Guid deliveryId, WebhookService service, HttpContext context) =>
                (await service.RedeliverAsync(subscriptionId, deliveryId, context.RequestAborted).ConfigureAwait(false)).Match(delivery => Results.Accepted(value: delivery), error => error.ToProblem()))
            .WithName("RedeliverWebhook").Produces<WebhookDeliveryDto>(StatusCodes.Status202Accepted).RequirePermission(Permission.ManageIntegrations).Audited("webhook.redeliver", "webhook");
    }
}
