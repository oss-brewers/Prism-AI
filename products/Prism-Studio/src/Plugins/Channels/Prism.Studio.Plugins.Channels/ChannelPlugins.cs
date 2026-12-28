using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Extensions;

namespace Prism.Studio.Plugins.Channels;

/// <summary>What the platforms need of the host: the clock, and the guarded HTTP client (<see cref="Infrastructure.Http.GuardedHttpClientFactory"/>),
/// which the host registers with its outbound settings.</summary>
internal static class ChannelPluginServices
{
    public static void Add(StudioPluginBuilder builder) => builder.Services.TryAddSingleton(TimeProvider.System);
}

/// <summary>The Microsoft Teams platform (T9.6).</summary>
public sealed class TeamsPlugin : IStudioPlugin
{
    /// <inheritdoc />
    public string Id => "channel.teams";

    /// <inheritdoc />
    public void Register(StudioPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ChannelPluginServices.Add(builder);
        builder.AddChannel<TeamsChannel>();
    }
}

/// <summary>The Slack platforms (T9.6): the Events API and Socket Mode.</summary>
public sealed class SlackPlugin : IStudioPlugin
{
    /// <inheritdoc />
    public string Id => "channel.slack";

    /// <inheritdoc />
    public void Register(StudioPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ChannelPluginServices.Add(builder);
        builder.AddChannel<SlackChannel>();
        builder.AddChannel<SlackSocketChannel>();
    }
}

/// <summary>The Discord platform (T9.6).</summary>
public sealed class DiscordPlugin : IStudioPlugin
{
    /// <inheritdoc />
    public string Id => "channel.discord";

    /// <inheritdoc />
    public void Register(StudioPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ChannelPluginServices.Add(builder);
        builder.AddChannel<DiscordChannel>();
    }
}

/// <summary>The Telegram platforms (T9.6): the webhook and long polling.</summary>
public sealed class TelegramPlugin : IStudioPlugin
{
    /// <inheritdoc />
    public string Id => "channel.telegram";

    /// <inheritdoc />
    public void Register(StudioPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ChannelPluginServices.Add(builder);
        builder.AddChannel<TelegramChannel>();
        builder.AddChannel<TelegramPollingChannel>();
    }
}

/// <summary>The WhatsApp platform (T9.6).</summary>
public sealed class WhatsAppPlugin : IStudioPlugin
{
    /// <inheritdoc />
    public string Id => "channel.whatsapp";

    /// <inheritdoc />
    public void Register(StudioPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ChannelPluginServices.Add(builder);
        builder.AddChannel<WhatsAppChannel>();
    }
}
