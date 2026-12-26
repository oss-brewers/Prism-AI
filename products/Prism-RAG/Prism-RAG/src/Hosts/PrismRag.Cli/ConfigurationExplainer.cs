using System.Text.Json;
using System.Text.RegularExpressions;

namespace PrismRag.Cli;

/// <summary>One configuration key as a host would see it: its value, masked when secret, and the source that set it last.</summary>
internal sealed record ExplainedSetting(string Key, string Value, string Source);

/// <summary>
/// Explains the configuration a host started in a folder would read (design document 07, section 4): its
/// <c>appsettings.json</c>, then the file of its environment, then the environment variables, each overriding the one
/// before, as the hosts layer them. Secrets are masked.
/// </summary>
internal static partial class ConfigurationExplainer
{
    private const string Mask = "********";

    /// <summary>The roots of the keys an operator sets; other environment variables belong to the machine.</summary>
    private static readonly string[] _roots = ["PrismRag", "ConnectionStrings", "Logging", "Kestrel", "OTEL_", "ASPNETCORE_", "DOTNET_"];

    public static IReadOnlyList<ExplainedSetting> Explain(string directory, string? environmentName, IReadOnlyDictionary<string, string> variables)
    {
        var environment = environmentName
            ?? (variables.TryGetValue("DOTNET_ENVIRONMENT", out var dotnet) && dotnet.Length > 0 ? dotnet : null)
            ?? (variables.TryGetValue("ASPNETCORE_ENVIRONMENT", out var aspnet) && aspnet.Length > 0 ? aspnet : null)
            ?? "Production";
        var settings = new SortedDictionary<string, ExplainedSetting>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in new[] { "appsettings.json", $"appsettings.{environment}.json" })
        {
            var path = Path.Combine(directory, file);
            if (!File.Exists(path))
            {
                continue;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            foreach (var (key, value) in Flatten(document.RootElement, prefix: null))
            {
                settings[key] = new ExplainedSetting(key, value, file);
            }
        }

        foreach (var (name, value) in variables)
        {
            var key = name.Replace("__", ":", StringComparison.Ordinal);
            if (_roots.Any(root => key.StartsWith(root, StringComparison.OrdinalIgnoreCase)))
            {
                settings[key] = new ExplainedSetting(key, value, $"environment variable {name}");
            }
        }

        return [.. settings.Values.Select(setting => setting with { Value = Masked(setting.Key, setting.Value) })];
    }

    /// <summary>A value as it may be shown: a secret is masked, and so is the password of a connection string.</summary>
    public static string Masked(string key, string value)
    {
        var last = key[(key.LastIndexOf(':', StringComparison.Ordinal) + 1)..];
        if (key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase))
        {
            return ConnectionStringPassword().Replace(value, match => $"{match.Groups["name"].Value}={Mask}");
        }

        return SecretName().IsMatch(last) && value.Length > 0 ? Mask : value;
    }

    private static IEnumerable<(string Key, string Value)> Flatten(JsonElement element, string? prefix)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    foreach (var pair in Flatten(property.Value, prefix is null ? property.Name : $"{prefix}:{property.Name}"))
                    {
                        yield return pair;
                    }
                }

                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    foreach (var pair in Flatten(item, $"{prefix}:{index++}"))
                    {
                        yield return pair;
                    }
                }

                break;
            case JsonValueKind.Null:
                yield return (prefix ?? string.Empty, string.Empty);
                break;
            default:
                yield return (prefix ?? string.Empty, element.ValueKind == JsonValueKind.String ? element.GetString()! : element.GetRawText());
                break;
        }
    }

    [GeneratedRegex("(password|secret|token|apikey|api_key|key|credential)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SecretName();

    [GeneratedRegex(@"(?<name>password|pwd)\s*=\s*[^;]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ConnectionStringPassword();
}
