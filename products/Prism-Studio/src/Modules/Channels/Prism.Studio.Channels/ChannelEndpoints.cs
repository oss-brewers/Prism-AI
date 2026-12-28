using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel.Paging;

namespace Prism.Studio.Channels;

/// <summary>The routes of channels (T9.6; L09, section 1): the platforms the plugins bring and the workspace's channels, under the workspace; and the
/// webhook a platform calls, outside the workspace prefix and the session, which the channel's platform verifies.</summary>
public sealed class ChannelEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapWorkspaceGroup("channel-platforms", "Channels")
            .MapGet("/", (ChannelService service) => service.Platforms().ToHttpResult())
            .WithName("ListChannelPlatforms").WithSummary("The chat platforms the installed plugins bring, with the schema of their settings.")
            .Produces<IReadOnlyList<ChannelPlatformView>>().ProducesProblem(StatusCodes.Status403Forbidden);

        var channels = endpoints.MapWorkspaceGroup("channels", "Channels");
        channels.MapGet("/", async (ChannelService service, CancellationToken ct) => (await service.ListAsync(ct)).ToHttpResult())
            .WithName("ListChannels").WithSummary("The workspace's channels, by name, each with where its connection stands; secret settings are never shown.")
            .Produces<Page<ChannelView>>().ProducesProblem(StatusCodes.Status403Forbidden);
        channels.MapPost("/", async (ChannelService service, [FromBody] ChannelBody? body, CancellationToken ct) =>
            {
                var made = await service.CreateAsync(body, ct);
                return made.IsSuccess ? Results.Created($"{made.Value!.Id}", made.Value) : made.Error!.ToProblem();
            })
            .WithName("CreateChannel").WithSummary("Puts an app of kind channel on a chat platform; the channel answers once it is enabled.")
            .Produces<ChannelView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        channels.MapGet("/{channel:guid}", async (ChannelService service, Guid channel, CancellationToken ct) => (await service.GetAsync(channel, ct)).ToHttpResult())
            .WithName("GetChannel").WithSummary("A channel.").Produces<ChannelView>().ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapPut("/{channel:guid}", async (ChannelService service, Guid channel, [FromBody] ChannelBody? body, CancellationToken ct) =>
                (await service.UpdateAsync(channel, body, ct)).ToHttpResult())
            .WithName("UpdateChannel").WithSummary("Replaces a channel's name, app, settings and modes; it keeps its platform, and a secret setting left out stays as it was kept.")
            .Produces<ChannelView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        channels.MapDelete("/{channel:guid}", async (ChannelService service, Guid channel, CancellationToken ct) =>
            {
                var deleted = await service.DeleteAsync(channel, ct);
                return deleted.IsSuccess ? Results.NoContent() : deleted.Error!.ToProblem();
            })
            .WithName("DeleteChannel").WithSummary("Deletes a channel, its conversations and its secret settings; the sessions stay the app's.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        channels.MapPost("/{channel:guid}:enable", async (ChannelService service, Guid channel, CancellationToken ct) => (await service.EnableAsync(channel, true, ct)).ToHttpResult())
            .WithName("EnableChannel").WithSummary("Enables a channel once its platform accepts its settings.")
            .Produces<ChannelView>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        channels.MapPost("/{channel:guid}:disable", async (ChannelService service, Guid channel, CancellationToken ct) => (await service.EnableAsync(channel, false, ct)).ToHttpResult())
            .WithName("DisableChannel").WithSummary("Disables a channel: it answers nothing, and its connection is closed.")
            .Produces<ChannelView>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        var hooks = endpoints.MapApiGroup("hooks/channels", "Channels");
        hooks.MapPost("/{channel:guid}", ReceiveAsync)
            .WithName("ReceiveChannelWebhook").WithSummary("A chat platform's call: the channel's platform verifies it (401 when it is not the platform's) and the message is answered later.")
            .Produces(StatusCodes.Status200OK).Produces(StatusCodes.Status401Unauthorized).Produces(StatusCodes.Status404NotFound).Produces(StatusCodes.Status413PayloadTooLarge)
            .AllowAnonymous();
        hooks.MapGet("/{channel:guid}", ReceiveAsync)
            .WithName("VerifyChannelWebhook").WithSummary("A chat platform's check of the webhook, such as WhatsApp's subscription handshake.")
            .Produces(StatusCodes.Status200OK).Produces(StatusCodes.Status403Forbidden).Produces(StatusCodes.Status404NotFound)
            .AllowAnonymous();
    }

    // A platform's call: its body read within the limit, then given to the channel's platform.
    private static async Task<IResult> ReceiveAsync(Guid channel, HttpContext context, ChannelWebhookReceiver receiver)
    {
        if (context.Request.ContentLength > ChannelWebhookReceiver.MaximumBytes)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
        {
            if (buffer.Length + read > ChannelWebhookReceiver.MaximumBytes)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), context.RequestAborted);
        }

        var request = new InboundHttpRequest(context.Request.Method, context.Request.Path, buffer.ToArray())
        {
            Headers = context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase),
            Query = context.Request.Query.ToDictionary(q => q.Key, q => q.Value.ToString(), StringComparer.Ordinal),
        };
        var reply = await receiver.ReceiveAsync(channel, request, context.RequestAborted);
        return reply.Body is null ? Results.StatusCode(reply.StatusCode) : Results.Text(reply.Body, reply.ContentType, statusCode: reply.StatusCode);
    }
}

/// <summary>The registration of the Channels module (T9.6).</summary>
public static class ChannelsServiceCollectionExtensions
{
    /// <summary>Adds the module's management, the platforms' webhooks and its routes, where Studio's API is served. The platforms are the plugins'
    /// (through <see cref="StudioPluginBuilder.AddChannel{T}"/>); the runner is the Apps module's <see cref="Apps.IChannelRuns"/>.</summary>
    public static IServiceCollection AddPrismStudioChannels(this IServiceCollection services, IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        AddCore(services, configuration);
        services.TryAddSingleton<ChannelWebhookReceiver>();
        services.TryAddScoped<ChannelService>();
        services.AddEndpointModule<ChannelEndpoints>();
        return services;
    }

    /// <summary>Adds the role <c>channels</c>: the worker that starts and follows the runs of the platforms' messages, and the connections of the
    /// platforms that need one.</summary>
    public static IServiceCollection AddPrismStudioChannelsRole(this IServiceCollection services, IConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        AddCore(services, configuration);
        services.TryAddSingleton<ChannelWork>();
        services.TryAddSingleton<ChannelWorker>();
        services.TryAddSingleton<ChannelConnections>();
        services.AddHostedService(sp => sp.GetRequiredService<ChannelWorker>());
        services.AddHostedService(sp => sp.GetRequiredService<ChannelConnections>());
        return services;
    }

    // What both the routes and the role need: the store, the platforms, the secrets, the replier and the settings.
    private static void AddCore(IServiceCollection services, IConfiguration? configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(_ =>
        {
            var options = new ChannelOptions();
            configuration?.GetSection(ChannelOptions.Section).Bind(options);
            return options;
        });
        services.TryAddSingleton<ChannelStore>();
        services.TryAddSingleton<ChannelCatalog>();
        services.TryAddSingleton<ChannelSecrets>();
        services.TryAddSingleton<ChannelReplier>();
    }
}
