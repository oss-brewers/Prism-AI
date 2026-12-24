using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Channels;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(TeamsPlugin))]
[assembly: PrismRagPlugin(typeof(SlackPlugin))]
[assembly: PrismRagPlugin(typeof(SlackSocketPlugin))]
[assembly: PrismRagPlugin(typeof(DiscordPlugin))]
[assembly: PrismRagPlugin(typeof(TelegramPlugin))]
[assembly: PrismRagPlugin(typeof(TelegramPollingPlugin))]
[assembly: PrismRagPlugin(typeof(WhatsAppPlugin))]

namespace PrismRag.Plugins.Channels;

/// <summary>The Microsoft Teams channel (WP-8.7).</summary>
public sealed class TeamsPlugin() : PrismRagPluginBase(PluginId, "Microsoft Teams channel", PortId.Channel)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "channel.teams";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddChannel<TeamsChannel>();
    }
}

/// <summary>The Slack channel (WP-8.7).</summary>
public sealed class SlackPlugin() : PrismRagPluginBase(PluginId, "Slack channel", PortId.Channel)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "channel.slack";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddChannel<SlackChannel>();
    }
}

/// <summary>The Slack (Socket Mode) channel (WP-8.7).</summary>
public sealed class SlackSocketPlugin() : PrismRagPluginBase(PluginId, "Slack (Socket Mode) channel", PortId.Channel)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "channel.slack-socket";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddChannel<SlackSocketChannel>();
    }
}

/// <summary>The Discord channel (WP-8.7).</summary>
public sealed class DiscordPlugin() : PrismRagPluginBase(PluginId, "Discord channel", PortId.Channel)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "channel.discord";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddChannel<DiscordChannel>();
    }
}

/// <summary>The Telegram channel (WP-8.7).</summary>
public sealed class TelegramPlugin() : PrismRagPluginBase(PluginId, "Telegram channel", PortId.Channel)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "channel.telegram";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddChannel<TelegramChannel>();
    }
}

/// <summary>The Telegram (long polling) channel (WP-8.7).</summary>
public sealed class TelegramPollingPlugin() : PrismRagPluginBase(PluginId, "Telegram (long polling) channel", PortId.Channel)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "channel.telegram-polling";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddChannel<TelegramPollingChannel>();
    }
}

/// <summary>The WhatsApp channel (WP-8.7).</summary>
public sealed class WhatsAppPlugin() : PrismRagPluginBase(PluginId, "WhatsApp channel", PortId.Channel)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "channel.whatsapp";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddChannel<WhatsAppChannel>();
    }
}
