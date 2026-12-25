using System.Net;
using Microsoft.Extensions.Configuration;

namespace Prism.Studio.Workspaces;

/// <summary>How a deployment is tenanted (L11, section 1): <c>Prism:Studio:Tenancy</c>.</summary>
public enum TenancyMode
{
    /// <summary>Workspaces, members and sign-in.</summary>
    Multi,

    /// <summary>One configured workspace and an implicit owner, with no sign-in, for evaluation on one machine (STU-WSP-9).</summary>
    Single,
}

/// <summary>The tenancy settings, read and validated at start-up.</summary>
public sealed class StudioTenancyOptions
{
    /// <summary>The section.</summary>
    public const string Section = "Prism:Studio:Tenancy";

    /// <summary>The subject of the implicit owner in single mode.</summary>
    public const string ImplicitOwner = "user:owner";

    /// <summary>The user identifier of the implicit owner in single mode, fixed so that rows it creates are the same on every start.</summary>
    public static readonly Guid ImplicitOwnerId = new("0193f5a0-0000-7000-8000-000000000001");

    /// <summary>The mode.</summary>
    public TenancyMode Mode { get; init; } = TenancyMode.Multi;

    /// <summary>The one workspace of single mode.</summary>
    public WorkspaceId? SingleWorkspace { get; init; }

    /// <summary>Permits single mode on an address other than the loopback one: anyone who reaches it is the workspace's owner.</summary>
    public bool AllowSingleOutsideLoopback { get; init; }

    /// <summary>Reads the settings and returns the problems, each naming its key. <paramref name="addresses"/> are the addresses the host
    /// listens on.</summary>
    public static (StudioTenancyOptions Options, IReadOnlyList<string> Problems) Read(IConfiguration configuration, IEnumerable<string> addresses)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var problems = new List<string>();
        var section = configuration.GetSection(Section);
        var mode = TenancyMode.Multi;
        if (section["Mode"] is { Length: > 0 } text && !Enum.TryParse(text, ignoreCase: true, out mode))
        {
            problems.Add($"'{Section}:Mode' is '{text}'; it is Multi or Single.");
        }

        WorkspaceId? workspace = null;
        if (section["SingleWorkspace"] is { Length: > 0 } slug)
        {
            if (WorkspaceId.TryParse(slug, out var id))
            {
                workspace = id;
            }
            else
            {
                problems.Add($"'{Section}:SingleWorkspace' is '{slug}', which is not a workspace identifier.");
            }
        }

        var allowOutside = bool.TryParse(section["AllowSingleOutsideLoopback"], out var allow) && allow;
        if (mode == TenancyMode.Single)
        {
            if (workspace is null && problems.Count == 0)
            {
                problems.Add($"'{Section}:SingleWorkspace' is required when '{Section}:Mode' is Single.");
            }

            var exposed = addresses.Where(a => !IsLoopback(a)).ToList();
            if (exposed.Count > 0 && !allowOutside)
            {
                problems.Add($"'{Section}:Mode' is Single, which makes anyone who reaches the host the owner of its workspace, and the host listens on {string.Join(", ", exposed)}. " +
                    $"Listen on a loopback address only, or set '{Section}:AllowSingleOutsideLoopback' to true.");
            }
        }

        return (new StudioTenancyOptions { Mode = mode, SingleWorkspace = workspace, AllowSingleOutsideLoopback = allowOutside }, problems);
    }

    internal static bool IsLoopback(string address)
    {
        if (!Uri.TryCreate(address.Replace("*", "0.0.0.0", StringComparison.Ordinal).Replace("+", "0.0.0.0", StringComparison.Ordinal), UriKind.Absolute, out var uri))
        {
            return false;
        }

        var host = uri.Host.Trim('[', ']');
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));
    }
}
