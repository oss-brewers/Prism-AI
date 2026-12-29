using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Prism.Studio.Kernel;

namespace Prism.Studio.Workspaces;

/// <summary>A caller that a development key stands for: a member of a workspace in a role, or a key bound to a workspace and, optionally, to apps.</summary>
public sealed record DevelopmentCaller(WorkspaceId Workspace, Principal Principal, WorkspaceRole? Role)
{
    /// <summary>The apps a key is scoped to, beyond those open to keys.</summary>
    public IReadOnlyList<Guid> Apps { get; init; } = [];
}

/// <summary>Credentials for development only, for a host without sign-in or API keys set up: bearer values from
/// <c>Prism:Studio:Development:Keys</c>, each naming a workspace and either a member (<c>Kind</c> set to <c>Member</c>, a <c>Subject</c> and a
/// <c>Role</c>) or a key (<c>Kind</c> set to <c>Key</c>, a <c>Subject</c> and optionally <c>Apps</c>). Refused in the environment <c>Production</c>.
/// A value is compared by its SHA-256, in constant time.</summary>
public sealed class DevelopmentKeys
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Studio:Development:Keys";

    /// <summary>The shortest value accepted.</summary>
    public const int MinimumLength = 24;

    private readonly (byte[] Hash, DevelopmentCaller Caller)[] _keys;

    /// <summary>Holds the given keys.</summary>
    public DevelopmentKeys(IEnumerable<(string Value, DevelopmentCaller Caller)> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        _keys = [.. keys.Select(k => (SHA256.HashData(Encoding.UTF8.GetBytes(k.Value)), k.Caller))];
    }

    /// <summary>No key.</summary>
    public static DevelopmentKeys None { get; } = new([]);

    /// <summary>The number of keys.</summary>
    public int Count => _keys.Length;

    /// <summary>The caller a bearer value stands for; null when it is none of the keys.</summary>
    public DevelopmentCaller? Find(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        DevelopmentCaller? found = null;
        foreach (var (key, caller) in _keys)
        {
            // Every key is compared, so that the time taken does not say which one matched.
            if (CryptographicOperations.FixedTimeEquals(key, hash))
            {
                found = caller;
            }
        }

        return found;
    }

    /// <summary>Reads the keys and returns the problems, each naming its key.</summary>
    public static (DevelopmentKeys Keys, IReadOnlyList<string> Problems) Read(IConfiguration configuration, bool production)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var problems = new List<string>();
        var keys = new List<(string, DevelopmentCaller)>();
        foreach (var entry in configuration.GetSection(Section).GetChildren())
        {
            var path = $"{Section}:{entry.Key}";
            var value = entry["Key"] ?? string.Empty;
            if (value.Length < MinimumLength)
            {
                problems.Add($"'{path}:Key' is shorter than {MinimumLength} characters.");
            }

            if (!WorkspaceId.TryParse(entry["Workspace"], out var workspace))
            {
                problems.Add($"'{path}:Workspace' is not a workspace identifier.");
                continue;
            }

            var subject = entry["Subject"] is { Length: > 0 } s ? s : entry.Key;
            var groups = List(entry["Groups"]);
            if (string.Equals(entry["Kind"], "Key", StringComparison.OrdinalIgnoreCase))
            {
                var apps = new List<Guid>();
                foreach (var app in List(entry["Apps"]))
                {
                    if (Guid.TryParse(app, out var id))
                    {
                        apps.Add(id);
                    }
                    else
                    {
                        problems.Add($"'{path}:Apps' holds '{app}', which is not an app identifier.");
                    }
                }

                keys.Add((value, new DevelopmentCaller(workspace, new Principal(workspace, subject.StartsWith("key:", StringComparison.Ordinal) ? subject : "key:" + subject, PrincipalKind.Service), null)
                {
                    Apps = apps,
                }));
                continue;
            }

            var role = WorkspaceRole.Builder;
            if (entry["Role"] is { Length: > 0 } text && !Enum.TryParse(text, ignoreCase: true, out role))
            {
                problems.Add($"'{path}:Role' is '{text}'; it is Viewer, Builder, Admin or Owner.");
            }

            keys.Add((value, new DevelopmentCaller(workspace, new Principal(workspace, subject, PrincipalKind.User) { Groups = groups }, role)));
        }

        if (keys.Count > 0 && production)
        {
            problems.Add($"'{Section}' holds development keys, which the environment Production refuses: they stand in for sign-in and API keys until T4.7.");
        }

        return (new DevelopmentKeys(keys), problems);
    }

    private static string[] List(string? text) => text?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
}
