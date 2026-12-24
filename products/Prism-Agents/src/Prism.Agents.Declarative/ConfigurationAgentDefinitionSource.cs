using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Definition;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Declarative;

/// <summary>Agents defined in configuration, under <c>Prism:Agents:Agents:&lt;name&gt;</c> (design 04, section 2.3; EXT-4): the instructions, the
/// model or route and its fallbacks, the parameters, the limits, the approval rules, and the tools and context providers by the names code
/// registered them under (<see cref="DeclarativeAgentsBuilderExtensions.AddNamedTool"/>, a tool of an <see cref="IToolProvider"/> in the
/// container, <see cref="DeclarativeAgentsBuilderExtensions.AddNamedContextProvider"/>). Configuration names code; it never defines it. A
/// declared definition is built with <see cref="AgentBuilder"/>, from the deployment's default limits, and checked by the same validator as one
/// built in code, every error naming its configuration key. The configuration is read at every lookup, so a changed definition is a new version
/// by its hash, and a run in flight keeps the version it started with, which the catalogue holds.</summary>
public sealed partial class ConfigurationAgentDefinitionSource : IAgentDefinitionSource
{
    /// <summary>The section that holds the agents, one subsection each.</summary>
    public const string SectionName = PrismAgentsOptions.SectionName + ":Agents";

    private static readonly string[] Members =
    [
        "Version", "Description", "Instructions", "Model", "Route", "FallbackModels", "Parameters", "Tools", "ContextProviders", "Limits", "Approvals",
        "HostedTools",
    ];

    private static readonly string[] ParameterMembers = ["Temperature", "TopP", "MaxOutputTokens", "StopSequences", "Seed", "ReasoningEffort"];

    private static readonly string[] RuleMembers = ["Tools", "MinimumRisk", "Approvers", "Expiry"];

    private static readonly string[] LimitMembers = [.. typeof(RunLimits).GetProperties().Where(p => p.CanWrite).Select(p => p.Name)];

    private readonly IConfiguration _configuration;
    private readonly IServiceProvider _services;

    /// <summary>Creates the source over a configuration and the host's services, where the named tools and context providers are.</summary>
    /// <param name="configuration">The configuration that holds <see cref="SectionName"/>.</param>
    /// <param name="services">The host's services.</param>
    public ConfigurationAgentDefinitionSource(IConfiguration configuration, IServiceProvider services)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <summary>The names of the agents the configuration declares now.</summary>
    public IReadOnlyList<string> Names => [.. _configuration.GetSection(SectionName).GetChildren().Select(c => c.Key)];

    /// <inheritdoc />
    /// <exception cref="AgentConfigurationException">The declared definition is not valid; every error names its configuration key.</exception>
    public ValueTask<AgentDefinition?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(name);
        ct.ThrowIfCancellationRequested();
        if (!_configuration.GetSection(SectionName).GetChildren().Any(c => string.Equals(c.Key, name, StringComparison.Ordinal)))
        {
            return ValueTask.FromResult<AgentDefinition?>(null);
        }

        var (definition, errors) = Read(name);
        return errors.Count > 0 ? throw new AgentConfigurationException(errors, name) : ValueTask.FromResult(definition);
    }

    /// <summary>Reads and builds an agent's declared definition.</summary>
    /// <param name="name">The agent's name.</param>
    /// <returns>The definition, or null with every error, each naming its key under <see cref="SectionName"/>.</returns>
    public (AgentDefinition? Definition, IReadOnlyList<ConfigurationError> Errors) Read(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var section = _configuration.GetSection(SectionName).GetSection(name);
        var prefix = $"{SectionName}:{name}";
        var errors = new List<ConfigurationError>();
        Unknown(section, prefix, Members, errors);
        var agent = new AgentBuilder(name);
        var options = _services.GetService<IOptions<PrismAgentsOptions>>()?.Value ?? new PrismAgentsOptions();
        Text(section, "Version", v => agent.WithVersion(v));
        Text(section, "Description", v => agent.WithDescription(v));
        agent.WithInstructions(section["Instructions"] ?? string.Empty);
        if (section["Route"] is { Length: > 0 } route)
        {
            if (section["Model"] is { Length: > 0 })
            {
                errors.Add(Error($"{prefix}:Route", "The agent names both a model and a route.", "Name one of Model and Route."));
            }

            agent.UseRoute(route);
        }
        else if (section["Model"] is { Length: > 0 } model)
        {
            agent.UseModel(model);
        }

        if (List(section.GetSection("FallbackModels")) is { Count: > 0 } fallbacks)
        {
            agent.WithFallback([.. fallbacks]);
        }

        ReadParameters(section.GetSection("Parameters"), $"{prefix}:Parameters", agent, errors);
        ReadTools(section.GetSection("Tools"), $"{prefix}:Tools", agent, errors);
        ReadContextProviders(section.GetSection("ContextProviders"), $"{prefix}:ContextProviders", agent, errors);
        ReadHostedTools(section.GetSection("HostedTools"), $"{prefix}:HostedTools", agent, errors);
        ReadLimits(section.GetSection("Limits"), $"{prefix}:Limits", RunLimits.FromOptions(options.Limits), agent, errors);
        ReadApprovals(section.GetSection("Approvals"), $"{prefix}:Approvals", agent, errors);
        try
        {
            var definition = agent.Build();
            return errors.Count > 0 ? (null, errors) : (definition, errors);
        }
        catch (AgentConfigurationException exception)
        {
            errors.AddRange(exception.Errors.Select(e => KeyOf(name, e, List(section.GetSection("Tools")))));
            return (null, errors);
        }
    }

    // The tools an agent declares, in order, for the keys of its errors.
    internal IReadOnlyList<string> ToolsOf(string name) => List(_configuration.GetSection(SectionName).GetSection(name).GetSection("Tools"));

    /// <summary>The error of a declared agent with its setting as the configuration key: a member such as <c>Limits.MaxSteps</c> becomes
    /// <c>Prism:Agents:Agents:&lt;name&gt;:Limits:MaxSteps</c>, a tool's member names the tool's place in the list. An error that already names
    /// a key is returned as it is.</summary>
    /// <param name="name">The agent.</param>
    /// <param name="error">The error.</param>
    /// <param name="tools">The tool names the agent declares, in order.</param>
    /// <returns>The error, keyed.</returns>
    internal static ConfigurationError KeyOf(string name, ConfigurationError error, IReadOnlyList<string> tools)
    {
        if (error.Setting.StartsWith(SectionName + ":", StringComparison.Ordinal))
        {
            return error;
        }

        var setting = error.Setting.Replace("Approvals.Rules[", "Approvals[", StringComparison.Ordinal);
        setting = ToolMember().Replace(setting, m =>
        {
            var index = tools.ToList().IndexOf(m.Groups["tool"].Value);
            return index >= 0 ? $"Tools:{index.ToString(CultureInfo.InvariantCulture)}" : "Tools";
        });
        setting = Indexer().Replace(setting, ":$1").Replace('.', ':');
        return error with { Setting = $"{SectionName}:{name}:{setting}" };
    }

    private void ReadTools(IConfigurationSection section, string prefix, AgentBuilder agent, List<ConfigurationError> errors)
    {
        var named = _services.GetServices<NamedTool>().ToList();
        var providers = _services.GetServices<IToolProvider>().ToList();
        var entries = section.GetChildren().ToList();
        foreach (var entry in entries)
        {
            var name = entry.Value;
            var key = $"{prefix}:{entry.Key}";
            if (string.IsNullOrWhiteSpace(name))
            {
                errors.Add(Error(key, "The entry names no tool.", "Name a tool that code registered."));
                continue;
            }

            if (named.FirstOrDefault(t => string.Equals(t.Function.Name, name, StringComparison.Ordinal)) is { } tool)
            {
                agent.AddTool(tool.Function, tool.Risk, tool.Configure ?? (static _ => { }));
            }
            else if (providers.FirstOrDefault(p => Describes(p, name)) is { } provider)
            {
                agent.AddTools(provider, name);
            }
            else
            {
                var known = named.Select(t => t.Function.Name).Concat(providers.SelectMany(Described)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                errors.Add(new ConfigurationError(AgentErrorCodes.ToolInvalid, key, $"No tool '{name}' is registered in code; configuration names tools, it does not define them.",
                    known.Count == 0 ? "Register the tool with AddNamedTool, or an IToolProvider that describes it." : $"Name one of: {string.Join(", ", known)}."));
            }
        }
    }

    private void ReadContextProviders(IConfigurationSection section, string prefix, AgentBuilder agent, List<ConfigurationError> errors)
    {
        var named = _services.GetServices<NamedContextProvider>().ToList();
        foreach (var entry in section.GetChildren())
        {
            if (named.FirstOrDefault(p => string.Equals(p.Name, entry.Value, StringComparison.Ordinal)) is { } provider)
            {
                agent.AddContextProvider(provider.Factory(_services));
            }
            else
            {
                errors.Add(new ConfigurationError(AgentErrorCodes.ConfigurationInvalid, $"{prefix}:{entry.Key}",
                    $"No context provider '{entry.Value}' is registered in code.", "Register it with AddNamedContextProvider, or remove the entry."));
            }
        }
    }

    // The tools a model's provider runs itself that the agent enables (design 05, section 10; WP-6.10), by kind: CodeInterpreter or WebSearch. A
    // hosted MCP server needs its address and its tools, for which configuration has no form: it is enabled in code (EnableHostedTool). The
    // tenant's and the deployment's permission, and the model's offer, are checked as for an agent built in code.
    private static void ReadHostedTools(IConfigurationSection section, string prefix, AgentBuilder agent, List<ConfigurationError> errors)
    {
        foreach (var entry in section.GetChildren())
        {
            if (string.Equals(entry.Value, nameof(HostedToolKind.CodeInterpreter), StringComparison.OrdinalIgnoreCase))
            {
                agent.EnableHostedTool(new HostedCodeInterpreterTool());
            }
            else if (string.Equals(entry.Value, nameof(HostedToolKind.WebSearch), StringComparison.OrdinalIgnoreCase))
            {
                agent.EnableHostedTool(new HostedWebSearchTool());
            }
            else if (string.Equals(entry.Value, nameof(HostedToolKind.McpServer), StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(Error($"{prefix}:{entry.Key}", "A hosted MCP server needs its address and its tools, which configuration does not declare.",
                    "Enable it in code with EnableHostedTool(new HostedMcpServerTool(...)), or remove the entry."));
            }
            else
            {
                errors.Add(Error($"{prefix}:{entry.Key}", $"'{entry.Value}' is not a kind of hosted tool.", "Use CodeInterpreter or WebSearch."));
            }
        }
    }

    private static void ReadParameters(IConfigurationSection section, string prefix, AgentBuilder agent, List<ConfigurationError> errors)
    {
        if (!section.GetChildren().Any())
        {
            return;
        }

        Unknown(section, prefix, ParameterMembers, errors);
        var temperature = Number<float>(section, prefix, "Temperature", errors);
        var topP = Number<float>(section, prefix, "TopP", errors);
        var maxOutput = Number<int>(section, prefix, "MaxOutputTokens", errors);
        var seed = Number<long>(section, prefix, "Seed", errors);
        var stops = List(section.GetSection("StopSequences"));
        var effort = section["ReasoningEffort"];
        agent.WithParameters(p => p with
        {
            Temperature = temperature ?? p.Temperature,
            TopP = topP ?? p.TopP,
            MaxOutputTokens = maxOutput ?? p.MaxOutputTokens,
            Seed = seed ?? p.Seed,
            StopSequences = stops.Count > 0 ? stops : p.StopSequences,
            ReasoningEffort = effort ?? p.ReasoningEffort,
        });
    }

    private static void ReadLimits(IConfigurationSection section, string prefix, RunLimits defaults, AgentBuilder agent, List<ConfigurationError> errors)
    {
        Unknown(section, prefix, LimitMembers, errors);
        var limits = defaults with
        {
            MaxSteps = Number<int>(section, prefix, nameof(RunLimits.MaxSteps), errors) ?? defaults.MaxSteps,
            MaxTokens = Number<long>(section, prefix, nameof(RunLimits.MaxTokens), errors) ?? defaults.MaxTokens,
            MaxCost = Number<decimal>(section, prefix, nameof(RunLimits.MaxCost), errors) ?? defaults.MaxCost,
            MaxActiveTime = Duration(section, prefix, nameof(RunLimits.MaxActiveTime), errors) ?? defaults.MaxActiveTime,
            MaxToolCallsPerStep = Number<int>(section, prefix, nameof(RunLimits.MaxToolCallsPerStep), errors) ?? defaults.MaxToolCallsPerStep,
            MaxParallelToolCalls = Number<int>(section, prefix, nameof(RunLimits.MaxParallelToolCalls), errors) ?? defaults.MaxParallelToolCalls,
            MaxDepth = Number<int>(section, prefix, nameof(RunLimits.MaxDepth), errors) ?? defaults.MaxDepth,
            MaxAgents = Number<int>(section, prefix, nameof(RunLimits.MaxAgents), errors) ?? defaults.MaxAgents,
            RepeatedCallLimit = Number<int>(section, prefix, nameof(RunLimits.RepeatedCallLimit), errors) ?? defaults.RepeatedCallLimit,
            MaxOutputRepairs = Number<int>(section, prefix, nameof(RunLimits.MaxOutputRepairs), errors) ?? defaults.MaxOutputRepairs,
        };
        agent.WithLimits(_ => limits);
    }

    private static void ReadApprovals(IConfigurationSection section, string prefix, AgentBuilder agent, List<ConfigurationError> errors)
    {
        foreach (var rule in section.GetChildren())
        {
            var key = $"{prefix}:{rule.Key}";
            Unknown(rule, key, RuleMembers, errors);
            ToolRisk? risk = null;
            if (rule["MinimumRisk"] is { } text)
            {
                if (Enum.TryParse<ToolRisk>(text, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
                {
                    risk = parsed;
                }
                else
                {
                    errors.Add(Error($"{key}:MinimumRisk", $"The risk class is '{text}', which is not a class.", "Set it to ReadOnly, StateChanging or Destructive."));
                }
            }

            var expiry = Duration(rule, key, "Expiry", errors);
            var tools = List(rule.GetSection("Tools"));
            var approvers = List(rule.GetSection("Approvers"));
            agent.RequireApproval(r =>
            {
                if (tools.Count > 0)
                {
                    r.ForTool([.. tools]);
                }

                if (risk is { } minimum)
                {
                    r.ForRisk(minimum);
                }

                if (approvers.Count > 0)
                {
                    r.AssignTo([.. approvers]);
                }

                if (expiry is { } after)
                {
                    r.ExpiresAfter(after);
                }
            });
        }
    }

    private static bool Describes(IToolProvider provider, string name) => Described(provider).Contains(name, StringComparer.Ordinal);

    private static IEnumerable<string> Described(IToolProvider provider)
    {
        try
        {
            return (provider.Describe() ?? []).Select(d => d.Name);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A provider that cannot describe itself is reported by the tool registry when it is named; it names nothing here.
            return [];
        }
    }

    private static void Text(IConfigurationSection section, string key, Action<string> apply)
    {
        if (section[key] is { Length: > 0 } value)
        {
            apply(value);
        }
    }

    private static List<string> List(IConfigurationSection section) =>
        [.. section.GetChildren().OrderBy(c => int.TryParse(c.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : int.MaxValue).Select(c => c.Value ?? string.Empty)];

    private static T? Number<T>(IConfigurationSection section, string prefix, string key, List<ConfigurationError> errors)
        where T : struct, INumber<T>
    {
        if (section[key] is not { } text)
        {
            return null;
        }

        if (T.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        errors.Add(Error($"{prefix}:{key}", $"The value is '{text}', which is not a number.", "Write a number, such as 12, in the invariant culture."));
        return null;
    }

    private static TimeSpan? Duration(IConfigurationSection section, string prefix, string key, List<ConfigurationError> errors)
    {
        if (section[key] is not { } text)
        {
            return null;
        }

        if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        errors.Add(Error($"{prefix}:{key}", $"The value is '{text}', which is not a time span.", "Write a time span such as 00:10:00."));
        return null;
    }

    // A key the section does not know is reported, so that a misspelt setting is never ignored.
    private static void Unknown(IConfigurationSection section, string prefix, string[] known, List<ConfigurationError> errors)
    {
        foreach (var child in section.GetChildren().Where(c => !known.Contains(c.Key, StringComparer.OrdinalIgnoreCase)))
        {
            errors.Add(Error($"{prefix}:{child.Key}", $"'{child.Key}' is not a setting of this section.", $"Use one of: {string.Join(", ", known)}."));
        }
    }

    private static ConfigurationError Error(string key, string message, string fix) => new(AgentErrorCodes.ConfigurationInvalid, key, message, fix);

    [GeneratedRegex(@"Tools\[(?<tool>[^\]]*)\]")]
    private static partial Regex ToolMember();

    [GeneratedRegex(@"\[([^\]]*)\]")]
    private static partial Regex Indexer();
}

/// <summary>A tool that code registered for declared agents to name.</summary>
internal sealed record NamedTool(Microsoft.Extensions.AI.AIFunction Function, ToolRisk Risk, Action<ToolOptions>? Configure);

/// <summary>A context provider that code registered for declared agents to name.</summary>
internal sealed record NamedContextProvider(string Name, Func<IServiceProvider, AIContextProvider> Factory);
