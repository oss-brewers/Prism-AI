using System.Net;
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

    /// <summary>The API key, when signed in with one.</summary>
    public string? ApiKey { get; set; }

    /// <summary>The session cookies, when signed in with a password.</summary>
    public List<StoredCookie>? Cookies { get; set; }

    [JsonIgnore]
    public bool SignedIn => ApiKey is not null || Cookies is { Count: > 0 };

    [JsonIgnore]
    public string Credential => ApiKey is not null ? "api key" : Cookies is { Count: > 0 } ? "session" : "none";

    /// <summary>The session cookies as a container for the client.</summary>
    public CookieContainer CookieContainer()
    {
        var container = new CookieContainer();
        foreach (var cookie in Cookies ?? [])
        {
            container.Add(new Cookie(cookie.Name, cookie.Value, cookie.Path, cookie.Domain)
            {
                Secure = cookie.Secure,
                HttpOnly = cookie.HttpOnly,
                Expires = cookie.Expires?.UtcDateTime ?? DateTime.MinValue,
            });
        }

        return container;
    }

    /// <summary>Keeps the cookies a session holds now, such as a renewed one.</summary>
    public void KeepCookies(CookieContainer container) =>
        Cookies = [.. container.GetAllCookies().Where(cookie => !cookie.Expired).Select(cookie => new StoredCookie(cookie.Name, cookie.Value, cookie.Domain, cookie.Path, cookie.Expires == DateTime.MinValue ? null : new DateTimeOffset(cookie.Expires.ToUniversalTime()), cookie.Secure, cookie.HttpOnly))];

    /// <summary>Forgets the credential, and keeps the server and workspace.</summary>
    public void SignOut()
    {
        ApiKey = null;
        Cookies = null;
    }
}

/// <summary>A cookie of a session, as a profile keeps it.</summary>
internal sealed record StoredCookie(string Name, string Value, string Domain, string Path, DateTimeOffset? Expires, bool Secure, bool HttpOnly);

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
