using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Abstractions.Channels;
using PrismRag.Channels.Application;
using PrismRag.Channels.Contracts;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Channels.Endpoints;

/// <summary>
/// The Channels module's routes (FR-CH-001…007): the platforms the plugins bring, which every member reads; the
/// workspace's channels, enabled and disabled, with their runtime status, which its owners and admins manage; and the
/// webhook a platform sends its messages to, which the channel's plugin verifies.
/// </summary>
internal sealed class ChannelsEndpointModule : IEndpointModule
{
    /// <summary>The most bytes of a webhook's body read.</summary>
    public const int MaximumWebhookBytes = 1024 * 1024;

    private const string Webhook = "A chat platform sends its messages here; the channel's plugin verifies the platform's signature or token before anything is read.";

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapApiGroup("channel-plugins", "Channels").Protected()
            .MapGet("/", (ChannelCatalog catalog) => Results.Ok(catalog.List()))
            .WithName("ListChannelPlugins").Produces<IReadOnlyList<ChannelPluginDto>>().RequirePermission(Permission.Read);

        var channels = endpoints.MapApiGroup("channels", "Channels").Protected();
        channels.MapGet("/", async (ChannelService service, HttpContext context) => Results.Ok(await service.ListAsync(context.RequestAborted).ConfigureAwait(false)))
            .WithName("ListChannels").Produces<IReadOnlyList<ChannelDto>>().RequirePermission(Permission.ManageIntegrations);
        channels.MapPost("/", async (ChannelRequest request, ChannelService service, HttpContext context) =>
                (await service.CreateAsync(request, context.RequestAborted).ConfigureAwait(false))
                    .Match(channel => Results.Created(new Uri($"/api/v1/channels/{channel.Id}", UriKind.Relative), channel), error => error.ToProblem()))
            .WithName("CreateChannel").Produces<ChannelDto>(StatusCodes.Status201Created)
            .RequirePermission(Permission.ManageIntegrations).Audited("channel.create", "channel");
        channels.MapGet("/{channelId:guid}", async (Guid channelId, ChannelService service, HttpContext context) =>
                (await service.GetAsync(channelId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetChannel").Produces<ChannelDto>().RequirePermission(Permission.ManageIntegrations);
        channels.MapPut("/{channelId:guid}", async (Guid channelId, ChannelRequest request, ChannelService service, HttpContext context) =>
                (await service.UpdateAsync(channelId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("UpdateChannel").Produces<ChannelDto>().RequirePermission(Permission.ManageIntegrations).Audited("channel.update", "channel");
        channels.MapDelete("/{channelId:guid}", async (Guid channelId, ChannelService service, HttpContext context) =>
                (await service.DeleteAsync(channelId, context.RequestAborted).ConfigureAwait(false)) is { IsSuccess: true } ? Results.NoContent() : ChannelService.NotFound.ToProblem())
            .WithName("DeleteChannel").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.ManageIntegrations).Audited("channel.delete", "channel");
        channels.MapPost("/{channelId:guid}:enable", async (Guid channelId, ChannelService service, HttpContext context) =>
                (await service.EnableAsync(channelId, enabled: true, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("EnableChannel").Produces<ChannelDto>().RequirePermission(Permission.ManageIntegrations).Audited("channel.enable", "channel");
        channels.MapPost("/{channelId:guid}:disable", async (Guid channelId, ChannelService service, HttpContext context) =>
                (await service.EnableAsync(channelId, enabled: false, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("DisableChannel").Produces<ChannelDto>().RequirePermission(Permission.ManageIntegrations).Audited("channel.disable", "channel");
        channels.MapGet("/{channelId:guid}/runtime", async (Guid channelId, ChannelService service, HttpContext context) =>
                (await service.RuntimeAsync(channelId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetChannelRuntime").Produces<ChannelRuntimeDto>().RequirePermission(Permission.ManageIntegrations);

        var hooks = endpoints.MapApiGroup("hooks/channels", "Channels");
        foreach (var method in new[] { "GET", "POST" })
        {
            hooks.MapMethods("/{channelId:guid}", [method], HandleWebhookAsync)
                .WithName(method == "GET" ? "VerifyChannelWebhook" : "ReceiveChannelWebhook").Produces(StatusCodes.Status200OK).AllowAnonymousBecause(Webhook);
        }
    }

    // A platform's request: its body read within the limit, then given to the channel's plugin through the receiver.
    private static async Task<IResult> HandleWebhookAsync(Guid channelId, HttpContext context, ChannelWebhookReceiver receiver)
    {
        if (context.Request.ContentLength > MaximumWebhookBytes)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, context.RequestAborted).ConfigureAwait(false);
        if (buffer.Length > MaximumWebhookBytes)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        var request = new InboundHttpRequest(context.Request.Method, context.Request.Path, buffer.ToArray())
        {
            Headers = context.Request.Headers.ToDictionary(header => header.Key, header => header.Value.ToString(), StringComparer.OrdinalIgnoreCase),
            Query = context.Request.Query.ToDictionary(query => query.Key, query => query.Value.ToString(), StringComparer.Ordinal),
        };
        var reply = await receiver.ReceiveAsync(channelId, request, context.RequestAborted).ConfigureAwait(false);
        return reply.Body is null ? Results.StatusCode(reply.StatusCode) : Results.Text(reply.Body, reply.ContentType, statusCode: reply.StatusCode);
    }
}
