using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Tools;
using Prism.Studio.Extensions;
using Prism.Studio.Plans;
using AgentsToolDescriptor = Prism.Agents.Tools.ToolDescriptor;

namespace Prism.Studio.Runtime.Tools;

/// <summary>A tool whose name, description and schema are the plan's, whatever its source (L05, section 7): the source supplies only what a call
/// does.</summary>
public sealed class PlannedFunction(ToolDescriptorPlan descriptor, Func<AIFunctionArguments, CancellationToken, ValueTask<object?>> invoke) : AIFunction
{
    /// <summary>The plan's descriptor.</summary>
    public ToolDescriptorPlan Descriptor { get; } = descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    /// <inheritdoc />
    public override string Name => Descriptor.Name;

    /// <inheritdoc />
    public override string Description => Descriptor.Description;

    /// <inheritdoc />
    public override JsonElement JsonSchema => Descriptor.ParameterSchema;

    /// <summary>A source's function, seen through the plan's descriptor.</summary>
    public static PlannedFunction Wrap(ToolDescriptorPlan descriptor, AIFunction inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        return inner as PlannedFunction is { } planned && planned.Descriptor == descriptor
            ? planned
            : new PlannedFunction(descriptor, (arguments, ct) => inner.InvokeAsync(arguments, ct));
    }

    /// <inheritdoc />
    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) => invoke(arguments, cancellationToken);
}

/// <summary>The tool sources of the runtime, by kind (L05, section 1).</summary>
public sealed class ToolSourceRegistry
{
    private readonly Dictionary<string, IToolSource> _byKind = new(StringComparer.Ordinal);

    /// <summary>Creates the registry; two sources of one kind are a configuration error.</summary>
    public ToolSourceRegistry(IEnumerable<IToolSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        foreach (var source in sources)
        {
            if (!_byKind.TryAdd(source.Kind, source))
            {
                throw new InvalidOperationException($"Two tool sources claim the kind '{source.Kind}': {_byKind[source.Kind].GetType().Name} and {source.GetType().Name}.");
            }
        }
    }

    /// <summary>The kinds.</summary>
    public IReadOnlyCollection<string> Kinds => _byKind.Keys;

    /// <summary>The source of a kind; null when no source has it.</summary>
    public IToolSource? For(string kind) => _byKind.GetValueOrDefault(kind);
}

/// <summary>An agent's planned tools, as one tool provider of Prism-Agents: it describes them with the plan's descriptors, and makes them for each
/// run through their sources, with the run's activation (L05, sections 3.1 and 7).</summary>
public sealed class PlannedToolProvider(WorkspaceId workspace, IReadOnlyList<(ToolPlan Plan, IToolSource Source)> tools, Secrets.ISecretReader? secrets) : IToolProvider
{
    /// <summary>The provider's name.</summary>
    public const string ProviderName = "studio.plan";

    /// <inheritdoc />
    public string Name => ProviderName;

    /// <summary>The tools' names, in the plan's order.</summary>
    public IReadOnlyList<string> Names => [.. tools.Select(t => t.Plan.Descriptor.Name)];

    /// <inheritdoc />
    public IReadOnlyList<AgentsToolDescriptor> Describe() => [.. tools.Select(t => Descriptor(t.Plan.Descriptor))];

    /// <summary>Prism-Agents' descriptor of a planned tool.</summary>
    public static AgentsToolDescriptor Descriptor(ToolDescriptorPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new AgentsToolDescriptor
        {
            Name = plan.Name,
            Description = plan.Description,
            ParameterSchema = plan.ParameterSchema,
            Risk = Enum.Parse<ToolRisk>(plan.Risk),
            Timeout = TimeSpan.FromSeconds(plan.TimeoutSeconds),
            MaxResultBytes = plan.MaxResultBytes,
            OnOverflow = Enum.Parse<ResultOverflow>(plan.OnOverflow),
            ErrorsEndRun = plan.ErrorsEndRun,
            ParallelSafe = plan.ParallelSafe,
            RequiresSandbox = plan.RequiresSandbox,
            CredentialKinds = plan.CredentialKinds,
        };
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<AIFunction>> CreateToolsAsync(ToolActivationContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        var activation = new ToolActivation(workspace, context.Services)
        {
            Run = new RunId(context.Run.Value),
            Agent = context.Agent,
            ReadCredential = secrets is null ? null : (name, token) => secrets.ReadAsync(workspace, name, token),
        };
        var functions = new List<AIFunction>(tools.Count);
        foreach (var (plan, source) in tools)
        {
            functions.Add(PlannedFunction.Wrap(plan.Descriptor, await source.CreateAsync(plan, activation, ct)));
        }

        return functions;
    }
}
