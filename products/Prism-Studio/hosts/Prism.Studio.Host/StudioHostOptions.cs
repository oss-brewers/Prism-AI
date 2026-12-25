using Microsoft.Extensions.Configuration;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Host;

/// <summary>The roles of a host (L11, section 2). One build serves every role; configuration chooses.</summary>
[Flags]
public enum HostRoles
{
    /// <summary>No role.</summary>
    None = 0,

    /// <summary>Studio's API but the app run routes; the web client's files; the keys; the runtime routes.</summary>
    Design = 1,

    /// <summary>The app, session, run, hook, public and OpenAI routes; the event streams.</summary>
    Apps = 2,

    /// <summary>Prism Gateway, Prism AI Workflow, Prism-Agents and the runtime pack. No route of Studio's.</summary>
    Runtime = 4,

    /// <summary>Prism-RAG, embedded.</summary>
    Context = 8,

    /// <summary>Leases only: schedules, timers, retention.</summary>
    Scheduler = 16,

    /// <summary>The channel hooks and sockets to messaging platforms.</summary>
    Channels = 32,

    /// <summary>Every role but <see cref="Context"/>, which is added when the context plane is enabled.</summary>
    All = Design | Apps | Runtime | Scheduler | Channels,
}

/// <summary>How a plane reaches its component (L06, section 1).</summary>
public enum PlaneBinding
{
    /// <summary>The component's services in this process.</summary>
    InProcess,

    /// <summary>The component's routes, at an address.</summary>
    Http,
}

/// <summary>The options of one plane: <c>Prism:Studio:Planes:&lt;Model|Agent|Run&gt;</c>.</summary>
public sealed class PlaneOptions
{
    /// <summary>The binding.</summary>
    public PlaneBinding Binding { get; set; } = PlaneBinding.InProcess;

    /// <summary>The component's address; required when the binding is <see cref="PlaneBinding.Http"/>.</summary>
    public Uri? Address { get; set; }

    /// <summary>The time limit of a read.</summary>
    public TimeSpan ReadTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The time limit of a write.</summary>
    public TimeSpan WriteTimeout { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>Everything the host decides at start-up, read once from configuration and validated (L11, section 1). A failure names the key
/// and the fix, and the host does not start.</summary>
public sealed class StudioHostSettings
{
    /// <summary>The configuration root of the host.</summary>
    public const string HostSection = "Prism:Studio:Host";

    /// <summary>The configuration root of the planes.</summary>
    public const string PlanesSection = "Prism:Studio:Planes";

    /// <summary>The connection string of the shared data source.</summary>
    public const string ConnectionStringKey = "Prism:Studio:Stores:PostgreSql:ConnectionString";

    /// <summary>The roles this host serves.</summary>
    public HostRoles Roles { get; private init; }

    /// <summary>The address people reach the design part at: the issuer of service tokens and links in emails.</summary>
    public Uri? PublicAddress { get; private init; }

    /// <summary>How long a stopping host lets in-flight work finish.</summary>
    public TimeSpan ShutdownGrace { get; private init; } = TimeSpan.FromSeconds(30);

    /// <summary>The model plane.</summary>
    public PlaneOptions Model { get; private init; } = new();

    /// <summary>The agent plane.</summary>
    public PlaneOptions Agent { get; private init; } = new();

    /// <summary>The run plane.</summary>
    public PlaneOptions Run { get; private init; } = new();

    /// <summary>Whether the context plane is on.</summary>
    public bool ContextEnabled { get; private init; }

    /// <summary>The connection string of the data source that Studio and the components share.</summary>
    public string? ConnectionString { get; private init; }

    /// <summary>The setting of the master key of content at rest, base64 of at least 32 bytes (T3.6, until a key provider over a key service
    /// arrives with T4.7).</summary>
    public const string ContentKeyKey = "Prism:Studio:Runtime:ContentKey";

    /// <summary>The master key of content at rest, when one is configured.</summary>
    public byte[]? ContentKey { get; private init; }

    /// <summary>The tenancy: multi, or the single workspace of an evaluation.</summary>
    public StudioTenancyOptions Tenancy { get; private init; } = new();

    /// <summary>Whether this host loads Prism Gateway, Prism AI Workflow and Prism-Agents: for the runtime role, and for any role that
    /// reaches one of them through a plane bound in process. Prism-Agents runs on Prism AI Workflow and Prism Gateway, so the three are
    /// loaded together.</summary>
    public bool LoadsComponents =>
        Has(HostRoles.Runtime) ||
        ((Roles & (HostRoles.Design | HostRoles.Apps | HostRoles.Scheduler | HostRoles.Channels)) != 0 &&
         (Model.Binding == PlaneBinding.InProcess || Agent.Binding == PlaneBinding.InProcess || Run.Binding == PlaneBinding.InProcess));

    /// <summary>Whether a role is on.</summary>
    public bool Has(HostRoles role) => (Roles & role) == role;

    /// <summary>Reads and validates the settings.</summary>
    /// <exception cref="StudioConfigurationException">One or more settings are wrong; the message names each key.</exception>
    public static StudioHostSettings Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var errors = new List<string>();
        var host = configuration.GetSection(HostSection);
        var contextEnabled = ReadBool(configuration, $"{PlanesSection}:Context:Enabled", false, errors);
        var roles = ReadRoles(host["Roles"], contextEnabled, errors);
        var settings = new StudioHostSettings
        {
            Roles = roles,
            PublicAddress = ReadUri(host["PublicAddress"], $"{HostSection}:PublicAddress", errors),
            ShutdownGrace = ReadTimeSpan(host["ShutdownGrace"], $"{HostSection}:ShutdownGrace", TimeSpan.FromSeconds(30), errors),
            Model = ReadPlane(configuration, "Model", errors),
            Agent = ReadPlane(configuration, "Agent", errors),
            Run = ReadPlane(configuration, "Run", errors),
            ContextEnabled = contextEnabled,
            ConnectionString = configuration[ConnectionStringKey] is { Length: > 0 } cs ? cs : null,
            Tenancy = ReadTenancy(configuration, errors),
            ContentKey = ReadContentKey(configuration[ContentKeyKey], errors),
        };

        if (settings.Tenancy.Mode == TenancyMode.Single && settings.ConnectionString is null)
        {
            errors.Add($"'{ConnectionStringKey}' is required when '{StudioTenancyOptions.Section}:Mode' is Single: the workspace is kept in PostgreSQL.");
        }

        if (settings.Has(HostRoles.Design) && settings.PublicAddress is null)
        {
            errors.Add($"'{HostSection}:PublicAddress' is required when the role 'design' is on: it is the issuer of service tokens and the base of links in emails.");
        }

        if (settings.Has(HostRoles.Context) && !contextEnabled)
        {
            errors.Add($"The role 'context' embeds Prism-RAG; set '{PlanesSection}:Context:Enabled' to true, or remove the role.");
        }

        if (settings.LoadsComponents && settings.ConnectionString is null)
        {
            errors.Add($"'{ConnectionStringKey}' is required: this host loads Prism Gateway, Prism AI Workflow and Prism-Agents, which store on PostgreSQL.");
        }

        if (errors.Count > 0)
        {
            throw new StudioConfigurationException(errors);
        }

        return settings;
    }

    private static byte[]? ReadContentKey(string? text, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var bytes = new byte[text.Length];
        if (!Convert.TryFromBase64String(text, bytes, out var written) || written < 32)
        {
            errors.Add($"'{ContentKeyKey}' is not base64 of at least 32 bytes.");
            return null;
        }

        return bytes[..written];
    }

    private static StudioTenancyOptions ReadTenancy(IConfiguration configuration, List<string> errors)
    {
        var (tenancy, problems) = StudioTenancyOptions.Read(configuration, ListenAddresses(configuration));
        errors.AddRange(problems);
        return tenancy;
    }

    /// <summary>The addresses the host listens on: <c>urls</c>, <c>ASPNETCORE_URLS</c>, or every interface at <c>ASPNETCORE_HTTP_PORTS</c>;
    /// Kestrel's loopback default when none is set.</summary>
    internal static IReadOnlyList<string> ListenAddresses(IConfiguration configuration)
    {
        if ((configuration["urls"] ?? configuration["ASPNETCORE_URLS"]) is { Length: > 0 } urls)
        {
            return urls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        if ((configuration["http_ports"] ?? configuration["ASPNETCORE_HTTP_PORTS"]) is { Length: > 0 } ports)
        {
            return ports.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => $"http://*:{p}").ToList();
        }

        return ["http://localhost:5000"];
    }

    private static HostRoles ReadRoles(string? value, bool contextEnabled, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            return HostRoles.All | (contextEnabled ? HostRoles.Context : HostRoles.None);
        }

        var roles = HostRoles.None;
        foreach (var part in value.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (Enum.TryParse<HostRoles>(part, ignoreCase: true, out var role) && role is not HostRoles.None and not HostRoles.All)
            {
                roles |= role;
            }
            else
            {
                errors.Add($"'{HostSection}:Roles' names '{part}', which is not a role. The roles are design, apps, runtime, context, scheduler and channels, or all.");
            }
        }

        return roles;
    }

    private static PlaneOptions ReadPlane(IConfiguration configuration, string plane, List<string> errors)
    {
        var key = $"{PlanesSection}:{plane}";
        var section = configuration.GetSection(key);
        var options = new PlaneOptions();
        if (section["Binding"] is { Length: > 0 } binding)
        {
            if (Enum.TryParse<PlaneBinding>(binding, ignoreCase: true, out var parsed))
            {
                options.Binding = parsed;
            }
            else
            {
                errors.Add($"'{key}:Binding' is '{binding}'; it is InProcess or Http.");
            }
        }

        options.Address = ReadUri(section["Address"], $"{key}:Address", errors);
        options.ReadTimeout = ReadTimeSpan(section["ReadTimeout"], $"{key}:ReadTimeout", options.ReadTimeout, errors);
        options.WriteTimeout = ReadTimeSpan(section["WriteTimeout"], $"{key}:WriteTimeout", options.WriteTimeout, errors);
        if (options.Binding == PlaneBinding.Http && options.Address is null)
        {
            errors.Add($"'{key}:Address' is required when the binding is Http.");
        }

        return options;
    }

    private static Uri? ReadUri(string? value, string key, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            return uri;
        }

        errors.Add($"'{key}' is '{value}', which is not an absolute http or https address.");
        return null;
    }

    private static TimeSpan ReadTimeSpan(string? value, string key, TimeSpan fallback, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        if (TimeSpan.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var span) && span > TimeSpan.Zero)
        {
            return span;
        }

        errors.Add($"'{key}' is '{value}', which is not a positive duration such as 00:00:30.");
        return fallback;
    }

    private static bool ReadBool(IConfiguration configuration, string key, bool fallback, List<string> errors)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        if (bool.TryParse(value, out var parsed))
        {
            return parsed;
        }

        errors.Add($"'{key}' is '{value}'; it is true or false.");
        return fallback;
    }
}

/// <summary>The host's configuration is wrong. The message lists every problem, each with its key.</summary>
public sealed class StudioConfigurationException(IReadOnlyList<string> problems)
    : Exception("Prism AI Studio cannot start:" + Environment.NewLine + string.Join(Environment.NewLine, problems.Select(p => "  - " + p)))
{
    /// <summary>The problems, each naming its key.</summary>
    public IReadOnlyList<string> Problems { get; } = problems;
}
