using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using PrismRag.Abstractions.Operations;
using PrismRag.Platform.Infrastructure;

namespace PrismRag.Platform.Administration;

/// <summary>
/// The runtime settings catalogue (FR-ADM-003): every setting the modules registered, typed and validated, with its
/// description, the values it may take, its default and the platform's value, as the administration console lists them.
/// </summary>
internal sealed class RuntimeSettingsCatalog(SettingsService settings)
{
    /// <summary>Every setting, by name.</summary>
    public async Task<IReadOnlyList<SettingResponse>> ListAsync(CancellationToken cancellationToken)
    {
        var list = new List<SettingResponse>();
        foreach (var key in settings.Keys.Values.OrderBy(key => key.Name, StringComparer.Ordinal))
        {
            list.Add(new SettingResponse(
                key.Name,
                key.Description,
                ScopeName(key.Scope),
                JsonSerializer.Serialize(key.DefaultValue, key.ValueType),
                await settings.PlatformValueAsync(key.Name, cancellationToken).ConfigureAwait(false),
                GroupOf(key.Name),
                TypeName(key.ValueType),
                key.Choices));
        }

        return list;
    }

    /// <summary>The part of a setting's name before the first dot.</summary>
    public static string GroupOf(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? name : name[..dot];
    }

    /// <summary>The kind of value a setting of the type holds, as the console edits it.</summary>
    public static string TypeName(Type type) =>
        type == typeof(int) || type == typeof(long) ? "integer"
        : type == typeof(bool) ? "boolean"
        : type == typeof(string) ? "string"
        : "json";

    private static string ScopeName(SettingScope scope) => scope switch
    {
        SettingScope.Platform => "platform",
        SettingScope.Workspace => "workspace",
        _ => "both",
    };
}

/// <summary>The settings of the platform's own: the log level of every host.</summary>
internal static class PlatformSettings
{
    /// <summary>The levels an operator may choose; the empty value keeps each host's configured levels.</summary>
    public static readonly IReadOnlyList<string> LogLevels = [string.Empty, .. Enum.GetNames<LogLevel>()];

    /// <summary>
    /// The least severe level every host writes (FR-ADM-003), applied on each host within seconds of a change; the empty
    /// value keeps the levels each host was configured with. A level configured for a category still applies to it.
    /// </summary>
    public static readonly SettingKey<string> LogLevel = new(
        "logging.level",
        string.Empty,
        SettingScope.Platform,
        "The least severe level every host writes to its logs, such as Warning or Debug; empty keeps the levels each host was configured with.",
        value => LogLevels.Contains(value, StringComparer.Ordinal) ? null : $"Choose one of {string.Join(", ", LogLevels.Skip(1))}, or nothing for the configured levels.")
    {
        Choices = LogLevels,
    };
}

/// <summary>
/// The log level in force on this host (<see cref="PlatformSettings.LogLevel"/>), as the logger factory sees it: a rule
/// for every category and provider, added after the configured rules so that it replaces their default level, and a
/// change token that makes the factory read the rules again. It depends on nothing, as the logger factory depends on it.
/// </summary>
internal sealed class RuntimeLogLevel : IConfigureOptions<LoggerFilterOptions>, IOptionsChangeTokenSource<LoggerFilterOptions>, IDisposable
{
    private CancellationTokenSource _token = new();
    private LogLevel? _level;

    /// <summary>The level in force, or null when the configured levels apply.</summary>
    public LogLevel? Level => _level;

    /// <inheritdoc />
    public string? Name => Options.DefaultName;

    /// <inheritdoc />
    public void Configure(LoggerFilterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (_level is { } level)
        {
            options.Rules.Add(new LoggerFilterRule(providerName: null, categoryName: null, logLevel: level, filter: null));
        }
    }

    /// <inheritdoc />
    public IChangeToken GetChangeToken() => new CancellationChangeToken(_token.Token);

    /// <summary>Puts a level in force, or the configured levels back with null; false when it was in force already.</summary>
    public bool Apply(LogLevel? level)
    {
        if (level == _level)
        {
            return false;
        }

        _level = level;
        var previous = Interlocked.Exchange(ref _token, new CancellationTokenSource());
        previous.Cancel();
        previous.Dispose();
        return true;
    }

    /// <inheritdoc />
    public void Dispose() => _token.Dispose();
}

/// <summary>
/// Reads <see cref="PlatformSettings.LogLevel"/> at start and whenever the setting changes on any host, which every
/// host hears through the settings' change notification, and puts it in force with <see cref="RuntimeLogLevel"/>.
/// </summary>
internal sealed partial class RuntimeLogLevelApplier(SettingsService settings, RuntimeLogLevel level, ILogger<RuntimeLogLevelApplier> logger) : BackgroundService
{
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly TaskCompletionSource _applied = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completed once the level was first read, for tests.</summary>
    public Task Applied => _applied.Task;

    /// <inheritdoc />
    public override void Dispose()
    {
        settings.Changed -= OnChanged;
        base.Dispose();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        settings.Changed += OnChanged;
        _changes.Writer.TryWrite(true);
        try
        {
            await foreach (var _ in _changes.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                await ApplyAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping.
        }
    }

    private void OnChanged(string name)
    {
        if (name == PlatformSettings.LogLevel.Name || name == SettingsService.AllSettings)
        {
            _changes.Writer.TryWrite(true);
        }
    }

    private async Task ApplyAsync(CancellationToken cancellationToken)
    {
        LogLevel? chosen;
        try
        {
            var text = await settings.GetAsync(PlatformSettings.LogLevel, null, cancellationToken).ConfigureAwait(false);
            chosen = Enum.TryParse<LogLevel>(text, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed) ? parsed : null;
        }
        catch (Exception exception) when (exception is Npgsql.NpgsqlException or InvalidOperationException or TimeoutException)
        {
            // The database is away; the level stays as it is, and the next change or reconnection reads it again.
            LogUnread(logger, exception);
            return;
        }
        finally
        {
            _applied.TrySetResult();
        }

        if (level.Apply(chosen))
        {
            LogApplied(logger, chosen is { } named ? Enum.GetName(named) ?? "configured" : "configured");
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The runtime log level could not be read; the current level stays")]
    private static partial void LogUnread(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "The log level is now {Level}")]
    private static partial void LogApplied(ILogger logger, string level);
}
