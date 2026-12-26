using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace PrismRag.Infrastructure.Hosting;

/// <summary>What a host process does. One build runs as different hosts by configuration alone.</summary>
[Flags]
public enum HostRoles
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>Serves the public HTTP API and the web client.</summary>
    Api = 1 << 0,

    /// <summary>Runs ingestion jobs.</summary>
    Ingestion = 1 << 1,

    /// <summary>Runs knowledge compilation jobs.</summary>
    Compilation = 1 << 2,

    /// <summary>Runs connector synchronisation.</summary>
    Sync = 1 << 3,

    /// <summary>Runs detached and resumed agent runs.</summary>
    Runs = 1 << 4,

    /// <summary>Holds the connections of chat channels.</summary>
    Channels = 1 << 5,

    /// <summary>Runs the schedules and the housekeeping that one instance at a time may do.</summary>
    Scheduler = 1 << 6,

    /// <summary>Every background role: all but <see cref="Api"/>.</summary>
    Background = Ingestion | Compilation | Sync | Runs | Channels | Scheduler,
}

/// <summary>The kind of host executable. It decides which roles the host may and must have.</summary>
public enum HostKind
{
    /// <summary><c>PrismRag.Api</c>: always serves HTTP, and may run background roles as well.</summary>
    Api = 0,

    /// <summary><c>PrismRag.Worker</c>: runs background roles and serves no public HTTP.</summary>
    Worker = 1,
}

/// <summary>Thrown at start-up when a host setting is not valid. The message names the setting.</summary>
public sealed class HostConfigurationException : Exception
{
    /// <summary>Creates the exception.</summary>
    public HostConfigurationException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public HostConfigurationException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public HostConfigurationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The path of the setting at fault.</summary>
    public string? Setting { get; init; }
}

/// <summary>The roles of this host, read from <c>Prism:Rag:Host:Roles</c>.</summary>
public sealed class HostRoleOptions
{
    /// <summary>The setting the roles are read from: a list, or one text with the roles separated by commas.</summary>
    public const string Setting = "Prism:Rag:Host:Roles";

    private static readonly (string Name, HostRoles Role)[] _names =
    [
        ("api", HostRoles.Api),
        ("ingestion", HostRoles.Ingestion),
        ("compilation", HostRoles.Compilation),
        ("sync", HostRoles.Sync),
        ("runs", HostRoles.Runs),
        ("channels", HostRoles.Channels),
        ("scheduler", HostRoles.Scheduler),
    ];

    private HostRoleOptions(HostKind kind, HostRoles roles)
    {
        Kind = kind;
        Roles = roles;
    }

    /// <summary>The kind of host.</summary>
    public HostKind Kind { get; }

    /// <summary>The roles this host runs.</summary>
    public HostRoles Roles { get; }

    /// <summary>The names of the roles this host runs, in a fixed order, as they are written in configuration.</summary>
    public IReadOnlyList<string> RoleNames => [.. _names.Where(entry => Roles.HasFlag(entry.Role)).Select(entry => entry.Name)];

    /// <summary>
    /// Reads the roles of a host. <c>all</c> stands for every role the kind of host may have. Without the
    /// setting, the API host serves HTTP only and the worker runs every background role. The API host always
    /// has the <c>api</c> role, listed or not; the worker never has it.
    /// </summary>
    /// <exception cref="HostConfigurationException">A role is not known, or the worker is given the <c>api</c> role.</exception>
    public static HostRoleOptions FromConfiguration(IConfiguration configuration, HostKind kind)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(Setting);
        var listed = (section.Value is { } text ? text.Split(',') : [.. section.GetChildren().Select(child => child.Value ?? string.Empty)])
            .Select(name => name.Trim())
            .Where(name => name.Length > 0)
            .ToArray();

        var roles = listed.Length == 0 && kind == HostKind.Worker ? HostRoles.Background : HostRoles.None;
        foreach (var name in listed)
        {
            if (string.Equals(name, "all", StringComparison.OrdinalIgnoreCase))
            {
                roles |= HostRoles.Background;
                continue;
            }

            var match = Array.Find(_names, entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));
            if (match.Name is null)
            {
                throw new HostConfigurationException(
                    $"The setting '{Setting}' holds '{name}', which is not a role. The roles are: {string.Join(", ", _names.Select(entry => entry.Name))}, or all.")
                {
                    Setting = Setting,
                };
            }

            roles |= match.Role;
        }

        if (kind == HostKind.Worker && roles.HasFlag(HostRoles.Api))
        {
            throw new HostConfigurationException(
                $"The setting '{Setting}' gives the worker the role 'api'. The worker serves no public HTTP; run the API host for that.")
            {
                Setting = Setting,
            };
        }

        return new HostRoleOptions(kind, kind == HostKind.Api ? roles | HostRoles.Api : roles);
    }
}

/// <summary>Says whether a role is switched on in this host, and registers the services of a role only then.</summary>
public sealed class RoleGate(HostRoleOptions options)
{
    /// <summary>The roles of this host.</summary>
    public HostRoleOptions Options { get; } = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>True when this host runs every one of the given roles.</summary>
    public bool IsEnabled(HostRoles role) => role != HostRoles.None && Options.Roles.HasFlag(role);
}

/// <summary>Registration of the services that belong to a role.</summary>
public static class RoleGateExtensions
{
    /// <summary>Reads the roles of the host and registers them and the gate.</summary>
    public static HostRoleOptions AddHostRoles(this IServiceCollection services, IConfiguration configuration, HostKind kind)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = HostRoleOptions.FromConfiguration(configuration, kind);
        services.AddSingleton(options);
        services.AddSingleton(new RoleGate(options));
        return options;
    }

    /// <summary>Registers a background service only when the host runs the role it belongs to.</summary>
    public static IServiceCollection AddHostedServiceForRole<TService>(this IServiceCollection services, HostRoleOptions options, HostRoles role)
        where TService : class, IHostedService
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        if (new RoleGate(options).IsEnabled(role))
        {
            services.AddHostedService<TService>();
        }

        return services;
    }
}
