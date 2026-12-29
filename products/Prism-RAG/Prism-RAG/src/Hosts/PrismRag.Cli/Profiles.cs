using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrismRag.Cli;

/// <summary>A deployment the CLI talks to, and who it is there.</summary>
internal sealed class Profile
{
    /// <summary>The deployment's address.</summary>
    public Uri? Server { get; set; }

    /// <summary>The workspace requests act in; the personal one when null.</summary>
    public string? Workspace { get; set; }

    /// <summary>The credential the CLI sends as <c>Authorization: Bearer</c>: an API key, or an access token of the deployment's identity provider.</summary>
    public string? ApiKey { get; set; }

    [JsonIgnore]
    public bool SignedIn => ApiKey is not null;

    /// <summary>The kind of credential: an API key has the form <c>prk_…</c> (L09, C6.2) or the older <c>prismrag_…</c>.</summary>
    [JsonIgnore]
    public string Credential => ApiKey is null ? "none" : ApiKey.StartsWith("prk_", StringComparison.Ordinal) || ApiKey.StartsWith("prismrag_", StringComparison.Ordinal) ? "api key" : "access token";

    /// <summary>Forgets the credential, and keeps the server and workspace.</summary>
    public void SignOut() => ApiKey = null;
}

/// <summary>The profiles, and which one is used when none is named.</summary>
internal sealed class ProfileDocument
{
    public string? Current { get; set; }

    public Dictionary<string, Profile> Profiles { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Keeps the profiles in <c>profiles.json</c> in the configuration folder. The file holds credentials, so on Linux and
/// macOS only its owner may read it; on Windows the folder is in the user's own profile.
/// </summary>
internal sealed class ProfileStore(string directory)
{
    public const string DefaultProfile = "default";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Path { get; } = System.IO.Path.Combine(directory, "profiles.json");

    public ProfileDocument Load()
    {
        if (!File.Exists(Path))
        {
            return new ProfileDocument();
        }

        using var stream = File.OpenRead(Path);
        return JsonSerializer.Deserialize<ProfileDocument>(stream, _json) ?? new ProfileDocument();
    }

    public void Save(ProfileDocument document)
    {
        Directory.CreateDirectory(directory);
        var temporary = Path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            JsonSerializer.Serialize(stream, document, _json);
        }

        File.Move(temporary, Path, overwrite: true);
    }
}
