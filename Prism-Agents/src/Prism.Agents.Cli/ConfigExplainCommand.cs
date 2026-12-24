using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Prism.Agents.Hosting;
using Prism.Agents.Stores.PostgreSql;

namespace Prism.Agents.Cli;

/// <summary><c>prism-agents config explain</c> (EXT-3; design 11, section 8): loads a configuration from JSON files and the environment, as a
/// host does; validates it with the runtime's own start-up check (<see cref="PrismAgentsConfigurationCheck"/>), so that it reports what the start
/// would stop on; and prints every effective value of <c>Prism:Agents</c> with its source, and each error with its fix. A value whose name says it
/// is a secret, such as a connection string, a password or a token, is printed as <c>***</c>.</summary>
internal static class ConfigExplainCommand
{
    /// <summary>What an effective value that no source set comes from.</summary>
    public const string DefaultSource = "default";

    /// <summary>How a secret's value is printed.</summary>
    public const string Masked = "***";

    private static readonly string[] SecretWords = ["password", "secret", "token", "apikey", "connectionstring", "credential", "privatekey"];

    public static CliCommand Command { get; } = new("config explain", "Validates a configuration with the runtime's validators, and prints each effective value with its source and each error with its fix.",
    [
        new("config", "A JSON configuration file, such as appsettings.json; may be repeated, the later file winning, as a host layers them.", Repeatable: true),
        new("environment", "The host's environment, which some rules depend on; Production when not given."),
        new("no-environment-variables", "Leaves the environment variables out of the configuration.", TakesValue: false),
    ], RunAsync);

    private static Task<CliResult> RunAsync(CliHost host, CliArguments arguments, CancellationToken ct)
    {
        var sources = new List<(string Name, Dictionary<string, string?> Values)>();
        foreach (var file in arguments.Values("config"))
        {
            sources.Add(($"file '{Path.GetFileName(file)}'", ReadJson(file)));
        }

        if (!arguments.Has("no-environment-variables"))
        {
            var variables = host.Environment.Where(e => e.Key.Contains("__", StringComparison.Ordinal))
                .ToDictionary(e => e.Key.Replace("__", ":", StringComparison.Ordinal), e => e.Value, StringComparer.OrdinalIgnoreCase);
            sources.Add(("environment variable", variables));
        }

        var builder = new ConfigurationBuilder();
        foreach (var (_, set) in sources)
        {
            builder.AddInMemoryCollection(set);
        }

        var configuration = builder.Build();
        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(new ToolEnvironment(arguments.Value("environment") ?? Environments.Production));
        services.AddSingleton(host.Time);
        var agents = services.AddPrismAgents(configuration);
        var postgreSql = configuration.GetSection(PostgreSqlStoreOptions.SectionName);
        if (postgreSql.Exists())
        {
            agents.AddPostgreSqlStores(configuration);
        }

        using var provider = services.BuildServiceProvider();

        // A host validates the PostgreSQL settings when it starts, before the engine's own check runs (ValidateOnStart): when they are wrong, the
        // start stops on them alone, and so does the explanation.
        var errors = new List<ConfigurationError>();
        if (postgreSql.Exists())
        {
            try
            {
                _ = provider.GetRequiredService<IOptions<PostgreSqlStoreOptions>>().Value;
            }
            catch (OptionsValidationException e)
            {
                errors.AddRange(e.Failures.Select(f => new ConfigurationError(AgentErrorCodes.ConfigurationInvalid, PostgreSqlStoreOptions.SectionName, f, "Correct the setting it names.")));
            }
        }

        if (errors.Count == 0)
        {
            errors.AddRange(PrismAgentsConfigurationCheck.Check(provider));
        }

        PostgreSqlStoreOptions? storeOptions = null;
        if (postgreSql.Exists())
        {
            storeOptions = new PostgreSqlStoreOptions();
            storeOptions.Bind(configuration);
        }

        var options = new OptionsFactory<PrismAgentsOptions>(provider.GetServices<IConfigureOptions<PrismAgentsOptions>>(), provider.GetServices<IPostConfigureOptions<PrismAgentsOptions>>())
            .Create(Options.DefaultName);
        var values = new List<(string Key, string Value, string Source)>();
        Flatten(options, PrismAgentsOptions.SectionName, values, sources, 0);
        if (storeOptions is not null)
        {
            values.RemoveAll(v => v.Key.StartsWith(PostgreSqlStoreOptions.SectionName + ":", StringComparison.OrdinalIgnoreCase));
            Flatten(storeOptions, PostgreSqlStoreOptions.SectionName, values, sources, 0);
        }

        var text = new List<string> { "Effective configuration of Prism:Agents:" };
        text.AddRange(values.Select(v => $"  {v.Key} = {v.Value}  ({v.Source})"));
        text.Add(string.Empty);
        text.Add(errors.Count == 0 ? "The configuration is valid: a host with it would start." : $"{errors.Count} error(s); a host with this configuration would not start:");
        text.AddRange(errors.Select(e => $"  {e.Setting}: {e.Message} Fix: {e.Fix} ({e.Code})"));
        var json = new JsonObject
        {
            ["environment"] = arguments.Value("environment") ?? Environments.Production,
            ["valid"] = errors.Count == 0,
            ["values"] = new JsonArray([.. values.Select(v => new JsonObject { ["key"] = v.Key, ["value"] = v.Value, ["source"] = v.Source })]),
            ["errors"] = new JsonArray([.. errors.Select(e => new JsonObject { ["code"] = e.Code, ["setting"] = e.Setting, ["message"] = e.Message, ["fix"] = e.Fix })]),
        };
        return Task.FromResult(new CliResult(errors.Count == 0 ? PrismAgentsCli.Success : PrismAgentsCli.Failure, json, text));
    }

    /// <summary>A JSON file as configuration keys: objects by their members, arrays by their indexes, as the JSON configuration provider reads it.</summary>
    internal static Dictionary<string, string?> ReadJson(string path)
    {
        if (!File.Exists(path))
        {
            throw new CliUsageException($"The configuration file '{path}' does not exist.");
        }

        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            Visit(document.RootElement, null, values);
        }
        catch (JsonException e)
        {
            throw new CliUsageException($"The configuration file '{Path.GetFileName(path)}' is not valid JSON: {e.Message}");
        }

        return values;
    }

    private static void Visit(JsonElement element, string? prefix, Dictionary<string, string?> values)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    Visit(property.Value, prefix is null ? property.Name : $"{prefix}:{property.Name}", values);
                }

                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    Visit(item, string.Create(CultureInfo.InvariantCulture, $"{prefix}:{index++}"), values);
                }

                break;
            case JsonValueKind.Null:
                values[prefix ?? string.Empty] = null;
                break;
            case JsonValueKind.String:
                values[prefix ?? string.Empty] = element.GetString();
                break;
            default:
                values[prefix ?? string.Empty] = element.GetRawText();
                break;
        }
    }

    // Every readable property of the options, depth first: a value is printed with the last source that set its key, or as a default.
    private static void Flatten(object? value, string key, List<(string, string, string)> values, List<(string Name, Dictionary<string, string?> Values)> sources, int depth)
    {
        var secret = IsSecret(key);
        if (value is null || IsLeaf(value.GetType()) || depth > 8)
        {
            values.Add((key, secret && value is not null ? Masked : Show(value), Source(key, sources)));
            return;
        }

        if (value is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                Flatten(entry.Value, $"{key}:{entry.Key}", values, sources, depth + 1);
            }

            return;
        }

        if (value is IEnumerable sequence)
        {
            var index = 0;
            foreach (var item in sequence)
            {
                Flatten(item, string.Create(CultureInfo.InvariantCulture, $"{key}:{index++}"), values, sources, depth + 1);
            }

            return;
        }

        foreach (var property in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.GetIndexParameters().Length == 0))
        {
            Flatten(property.GetValue(value), $"{key}:{property.Name}", values, sources, depth + 1);
        }
    }

    private static bool IsLeaf(Type type)
    {
        var t = Nullable.GetUnderlyingType(type) ?? type;
        return t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal) || t == typeof(TimeSpan) || t == typeof(DateTimeOffset) || t == typeof(DateTime)
            || t == typeof(Uri) || t == typeof(Guid) || t.Name.Contains("SecretReference", StringComparison.Ordinal);
    }

    private static bool IsSecret(string key)
    {
        var compact = key.Replace("_", string.Empty, StringComparison.Ordinal);
        return SecretWords.Any(w => compact.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    private static string Show(object? value) => value switch
    {
        null => "(none)",
        string s => s,
        bool b => b ? "true" : "false",
        TimeSpan t => t.ToString("c", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "(none)",
    };

    private static string Source(string key, List<(string Name, Dictionary<string, string?> Values)> sources)
    {
        for (var i = sources.Count - 1; i >= 0; i--)
        {
            if (sources[i].Values.ContainsKey(key))
            {
                return sources[i].Name == "environment variable" ? $"environment variable {key.Replace(":", "__", StringComparison.Ordinal)}" : sources[i].Name;
            }
        }

        return DefaultSource;
    }

    private sealed class ToolEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "prism-agents";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
