using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using NetArchTest.Rules;

namespace PrismRag.ArchitectureTests;

/// <summary>An assembly as the reference rules see it: its name and the names of what it references.</summary>
internal sealed record AssemblyNode(string Name, IReadOnlyList<string> References)
{
    public static AssemblyNode Of(Assembly assembly) =>
        new(assembly.GetName().Name!, [.. assembly.GetReferencedAssemblies().Select(reference => reference.Name!)]);
}

/// <summary>
/// The architecture rules of design document 01, each as a function that returns what breaks it. A rule is
/// run twice: against the product, where it must return nothing, and against a seeded violation, where it
/// must return something, which proves that the rule can fail.
/// </summary>
internal static class ArchitectureRules
{
    /// <summary>The modules: the platform's twelve and the Templates module of the context layer (C1.7).</summary>
    public static readonly string[] Modules =
    [
        "Identity", "Models", "Knowledge", "Ingestion", "Compilation", "Retrieval",
        "Conversations", "Agents", "Memory", "Connectors", "Channels", "Platform", "Templates",
    ];

    /// <summary>The modules every module may depend on.</summary>
    public static readonly string[] SharedModules = ["Identity", "Platform"];

    /// <summary>Which module may depend on the contracts of which, from the module graph of the design.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> AllowedModuleDependencies = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["Conversations"] = ["Retrieval", "Models"],
        ["Agents"] = ["Retrieval", "Models", "Memory", "Knowledge"],
        ["Retrieval"] = ["Knowledge", "Models"],
        ["Ingestion"] = ["Knowledge", "Models"],
        ["Compilation"] = ["Knowledge", "Models"],
        ["Connectors"] = ["Knowledge", "Ingestion"],
        ["Channels"] = ["Conversations", "Agents"],
        ["Memory"] = ["Models"],
        ["Knowledge"] = ["Models"],
    };

    /// <summary>The namespaces the domain model and the contracts must stay free of.</summary>
    public static readonly string[] FrameworkNamespaces = ["Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "Microsoft.Agents"];

    /// <summary>The assemblies the port contracts may reference besides the base class library.</summary>
    public static readonly string[] AllowedAbstractionsReferences =
    [
        "PrismRag.SharedKernel",
        "Microsoft.Extensions.AI.Abstractions",
        "Microsoft.Extensions.DependencyInjection.Abstractions",
        "Microsoft.Extensions.Configuration.Abstractions",
        "Microsoft.Extensions.Hosting.Abstractions",
        "Microsoft.Extensions.Diagnostics.HealthChecks.Abstractions",
    ];

    // The functional combinators of the result type take the asynchronous step as a delegate; the caller's
    // delegate carries the cancellation token.
    // PageRequest.BindAsync has the name and parameters minimal APIs look for when they bind a parameter.
    private static readonly string[] _cancellationExempt = ["PrismRag.SharedKernel.Result", "PrismRag.SharedKernel.Result`1", "PrismRag.SharedKernel.ResultExtensions", "PrismRag.Infrastructure.Api.PageRequest"];

    // ---- Module boundaries ---------------------------------------------------------------------------------

    /// <summary>
    /// A module references another module only through its contracts, only where the module graph has an
    /// edge, and never a plugin. <paramref name="prefix"/> is what the assembly names start with.
    /// </summary>
    public static IReadOnlyList<string> ModuleBoundaryViolations(IEnumerable<AssemblyNode> assemblies, string prefix = "PrismRag.")
    {
        var violations = new List<string>();

        foreach (var assembly in assemblies)
        {
            if (ModuleOf(assembly.Name, prefix) is not { } module)
            {
                continue;
            }

            foreach (var reference in assembly.References.Where(reference => reference.StartsWith(prefix, StringComparison.Ordinal)))
            {
                if (reference.StartsWith(prefix + "Plugins.", StringComparison.Ordinal))
                {
                    violations.Add($"{assembly.Name} references the plugin {reference}. Only hosts and test projects reference plugins.");
                    continue;
                }

                if (ModuleOf(reference, prefix) is not { } other || other == module)
                {
                    continue;
                }

                if (!reference.EndsWith(".Contracts", StringComparison.Ordinal))
                {
                    violations.Add($"{assembly.Name} references {reference}. A module reaches another module only through its Contracts project.");
                }
                else if (!SharedModules.Contains(other) && !AllowedModuleDependencies.GetValueOrDefault(module, []).Contains(other))
                {
                    violations.Add($"{assembly.Name} references {reference}. The module graph has no edge from {module} to {other}.");
                }
            }
        }

        return violations;
    }

    /// <summary>The cycles among the modules, each as the path that closes it. Contracts count as their module.</summary>
    public static IReadOnlyList<string> ModuleCycles(IEnumerable<AssemblyNode> assemblies, string prefix = "PrismRag.")
    {
        var edges = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var assembly in assemblies)
        {
            if (ModuleOf(assembly.Name, prefix) is not { } module)
            {
                continue;
            }

            var targets = edges.TryGetValue(module, out var existing) ? existing : edges[module] = new HashSet<string>(StringComparer.Ordinal);
            targets.UnionWith(assembly.References.Select(reference => ModuleOf(reference, prefix)).OfType<string>().Where(other => other != module));
        }

        var cycles = new List<string>();
        var inProgress = new HashSet<string>(StringComparer.Ordinal);
        var done = new HashSet<string>(StringComparer.Ordinal);

        // A depth-first walk: meeting a module that is still on the path closes a cycle.
        void Visit(string module, List<string> path)
        {
            inProgress.Add(module);
            path.Add(module);

            foreach (var next in edges.GetValueOrDefault(module, []).Order(StringComparer.Ordinal))
            {
                if (inProgress.Contains(next))
                {
                    cycles.Add(string.Join(" -> ", path.Skip(path.IndexOf(next)).Append(next)));
                }
                else if (!done.Contains(next))
                {
                    Visit(next, path);
                }
            }

            path.RemoveAt(path.Count - 1);
            inProgress.Remove(module);
            done.Add(module);
        }

        foreach (var module in edges.Keys.Order(StringComparer.Ordinal).Where(module => !done.Contains(module)))
        {
            Visit(module, []);
        }

        return [.. cycles.Distinct(StringComparer.Ordinal)];
    }

    // ---- Layering ------------------------------------------------------------------------------------------

    /// <summary>The types in a <c>Domain</c> namespace that depend on the persistence, web or agent framework.</summary>
    public static IReadOnlyList<string> DomainFrameworkDependencies(Assembly assembly)
    {
        var result = Types.InAssembly(assembly)
            .That().ResideInNamespaceMatching(@"(^|\.)Domain(\.|$)")
            .ShouldNot().HaveDependencyOnAny(FrameworkNamespaces)
            .GetResult();

        return [.. (result.FailingTypes ?? []).Select(type => $"{type.FullName} is a domain type and depends on a framework ({string.Join(", ", FrameworkNamespaces)}).")];
    }

    /// <summary>The namespace of the built-in workflow host, whose types nothing outside it may use (ADR-028).</summary>
    public const string BuiltInHostNamespace = "PrismRag.AI.Runs.InProcess";

    /// <summary>
    /// The types outside a workflow host's namespace that use one of its types: the run service and everything else reach
    /// execution only through <c>IWorkflowHost</c> (WP-3.6).
    /// </summary>
    public static IReadOnlyList<string> HostTypesUsedOutsideTheHost(Assembly assembly, string hostNamespace)
    {
        var hostTypes = Types.InAssembly(assembly).That().ResideInNamespace(hostNamespace).GetTypes()
            .Where(type => !type.FullName.Contains('/', StringComparison.Ordinal) && !type.FullName.Contains('+', StringComparison.Ordinal))
            .Select(type => type.FullName!)
            .ToArray();
        if (hostTypes.Length == 0)
        {
            return [];
        }

        var result = Types.InAssembly(assembly)
            .That().DoNotResideInNamespace(hostNamespace)
            .ShouldNot().HaveDependencyOnAny(hostTypes)
            .GetResult();
        return [.. (result.FailingTypes ?? []).Select(type => $"{type.FullName} is outside {hostNamespace} and uses one of its types.")];
    }

    /// <summary>The types of the given name that depend on a type they must not: the run service on the framework's runner.</summary>
    public static IReadOnlyList<string> ForbiddenDependency(Assembly assembly, string typeName, string forbidden)
    {
        var result = Types.InAssembly(assembly)
            .That().HaveName(typeName)
            .ShouldNot().HaveDependencyOnAny(forbidden)
            .GetResult();
        return [.. (result.FailingTypes ?? []).Select(type => $"{type.FullName} depends on {forbidden}.")];
    }

    /// <summary>The type whose use is forbidden in the request path.</summary>
    public const string SystemScopeType = "PrismRag.Infrastructure.Tenancy.SystemScope";

    /// <summary>
    /// The endpoints and request handlers that depend on the system scope, which crosses workspaces and is for
    /// administration and schedulers only (design document 02, section 7). An endpoint or handler is a type in
    /// an <c>Endpoints</c> or <c>Handlers</c> namespace, or one whose name ends with <c>Endpoints</c> or <c>Handler</c>.
    /// </summary>
    public static IReadOnlyList<string> SystemScopeInRequestPath(Assembly assembly)
    {
        var result = Types.InAssembly(assembly)
            .That().ResideInNamespaceMatching(@"(^|\.)(Endpoints|Handlers)(\.|$)")
            .Or().HaveNameEndingWith("Endpoints")
            .Or().HaveNameEndingWith("Handler")
            .ShouldNot().HaveDependencyOnAny(SystemScopeType)
            .GetResult();

        return [.. (result.FailingTypes ?? []).Select(type => $"{type.FullName} serves requests and uses {SystemScopeType}, which crosses workspaces.")];
    }

    /// <summary>The factories through which a model-provider plugin makes its clients.</summary>
    public static readonly string[] ProviderFactoryTypes =
    [
        "PrismRag.Abstractions.Models.IChatModelFactory",
        "PrismRag.Abstractions.Models.IEmbeddingModelFactory",
        "PrismRag.Abstractions.Models.IRerankModelFactory",
        "PrismRag.Abstractions.Models.ISpeechToTextModelFactory",
        "PrismRag.Abstractions.Models.ITextToSpeechModelFactory",
        "PrismRag.Abstractions.Models.IDocumentOcrModelFactory",
    ];

    /// <summary>
    /// The types that use a provider's client factories, which only the model resolver of the Models module may do, so
    /// that every model client is metered, limited and traced (WP-2.2). A plugin implements them, which is not a use.
    /// </summary>
    public static IReadOnlyList<string> ProviderFactoryUsers(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        if (assembly.GetName().Name == "PrismRag.Models")
        {
            return [];
        }

        var result = Types.InAssembly(assembly).ShouldNot().HaveDependencyOnAny(ProviderFactoryTypes).GetResult();
        return [.. (result.FailingTypes ?? [])
            .Where(type => !ProviderFactoryTypes.Contains(type.FullName) && !type.ReflectionType.GetInterfaces().Any(contract => ProviderFactoryTypes.Contains(contract.FullName)))
            .Select(type => $"{type.FullName} uses a model provider's client factory. Obtain model clients from IPlatformModelResolver.")];
    }

    /// <summary>The search of the port contracts, which only the Retrieval module calls.</summary>
    public const string SearchIndexType = "PrismRag.Abstractions.Search.ISearchIndex";

    /// <summary>
    /// The methods outside the Retrieval module that search the index (WP-4.3), read from their IL: every consumer
    /// obtains results through IRetrievalService, so that scope, permissions, the generation guard and ranking apply to
    /// every search. A store implements the search, which is not a call of it. The Memory module searches its own memory
    /// collections, which hold no chunks (design document 06, section 17; WP-7.8).
    /// </summary>
    public static IReadOnlyList<string> IndexSearchCallers(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        if (assembly.GetName().Name is "PrismRag.Retrieval" or "PrismRag.Memory")
        {
            return [];
        }

        using var module = Mono.Cecil.ModuleDefinition.ReadModule(assembly.Location);
        return [.. module.GetTypes()
            .SelectMany(type => type.Methods.Where(method => method.HasBody).Select(method => (Type: type, Method: method)))
            .Where(entry => entry.Method.Body.Instructions.Any(instruction =>
                instruction.Operand is Mono.Cecil.MethodReference { Name: "SearchAsync" } called && called.DeclaringType.FullName == SearchIndexType))
            .Select(entry => $"{entry.Type.FullName}.{entry.Method.Name} searches the index. Obtain results through IRetrievalService.")
            .Distinct(StringComparer.Ordinal)];
    }
    /// <summary>The public types of a contracts assembly that expose a type of the persistence, web or agent framework.</summary>
    public static IReadOnlyList<string> ContractFrameworkDependencies(Assembly assembly)
    {
        var result = Types.InAssembly(assembly)
            .That().ArePublic()
            .ShouldNot().HaveDependencyOnAny(FrameworkNamespaces)
            .GetResult();

        return [.. (result.FailingTypes ?? []).Select(type => $"{type.FullName} is a contract and depends on a framework ({string.Join(", ", FrameworkNamespaces)}).")];
    }

    /// <summary>The references of the port contracts that are neither on the allowed list nor part of the base class library.</summary>
    public static IReadOnlyList<string> DisallowedAbstractionsReferences(AssemblyNode abstractions) =>
        [.. abstractions.References
            .Where(reference => reference != "netstandard" && reference != "System" && !reference.StartsWith("System.", StringComparison.Ordinal))
            .Where(reference => !AllowedAbstractionsReferences.Contains(reference))
            .Select(reference => $"{abstractions.Name} references {reference}, which is not on the list of what the port contracts may reference.")];

    // ---- Visibility ----------------------------------------------------------------------------------------

    /// <summary>The public types of a module other than its one entry type, <c>&lt;Name&gt;Module</c>.</summary>
    public static IReadOnlyList<string> PublicTypesOfModule(Assembly assembly, string moduleName) =>
        [.. assembly.GetExportedTypes()
            .Where(type => type.Name != moduleName + "Module")
            .Select(type => $"{type.FullName} is public. In a module only {moduleName}Module is; everything else is reached through the contracts.")];

    /// <summary>The public types of an assembly that have no XML documentation in the file beside it.</summary>
    public static IReadOnlyList<string> UndocumentedPublicTypes(Assembly assembly)
    {
        var path = Path.ChangeExtension(assembly.Location, ".xml");
        if (!File.Exists(path))
        {
            return [$"The documentation file {Path.GetFileName(path)} is missing beside the assembly."];
        }

        var documented = XDocument.Load(path).Descendants("member")
            .Where(member => !string.IsNullOrWhiteSpace(member.Element("summary")?.Value) || member.Element("inheritdoc") is not null)
            .Select(member => (string?)member.Attribute("name"))
            .ToHashSet(StringComparer.Ordinal);

        return [.. assembly.GetExportedTypes()
            .Where(type => !documented.Contains("T:" + type.FullName!.Replace('+', '.')))
            .Select(type => $"{type.FullName} is public and has no documentation.")];
    }

    // ---- Conventions ---------------------------------------------------------------------------------------

    /// <summary>
    /// The asynchronous methods that do not end with <c>Async</c> or do not take a cancellation token.
    /// Methods that implement or override a member declared outside the product are not ours to shape.
    /// </summary>
    public static IReadOnlyList<string> AsyncConventionViolations(Assembly assembly, string productPrefix = "PrismRag.")
    {
        var violations = new List<string>();

        foreach (var type in TypesOf(assembly).Where(type => !typeof(Delegate).IsAssignableFrom(type) && !IsCompilerGenerated(type)))
        {
            var foreign = ForeignMembers(type, productPrefix);
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                if (!IsAsync(method.ReturnType) || method.IsSpecialName || IsCompilerGenerated(method) || foreign.Contains(Signature(method)))
                {
                    continue;
                }

                var name = $"{type.FullName}.{method.Name}";
                if (!method.Name.EndsWith("Async", StringComparison.Ordinal))
                {
                    violations.Add($"{name} is asynchronous and its name does not end with Async.");
                }

                var exempt = _cancellationExempt.Contains(type.FullName) || method.IsPrivate;
                if (!exempt && !method.GetParameters().Any(parameter => parameter.ParameterType == typeof(CancellationToken)))
                {
                    violations.Add($"{name} is asynchronous and takes no CancellationToken.");
                }
            }
        }

        return violations;
    }

    /// <summary>The repository methods that take the workspace context as a parameter. A repository gets it from its scope, so no caller can pass another workspace's.</summary>
    public static IReadOnlyList<string> RepositoryContextParameters(Assembly assembly) =>
        [.. TypesOf(assembly)
            .Where(type => type.Name.EndsWith("Repository", StringComparison.Ordinal))
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(method => method.GetParameters().Any(parameter => parameter.ParameterType.Name == "IWorkspaceContext"))
            .Select(method => $"{method.DeclaringType!.FullName}.{method.Name} takes an IWorkspaceContext parameter. A repository gets the workspace from its scope.")];

    /// <summary>The handlers whose <c>Handle</c> method does not return a result type.</summary>
    public static IReadOnlyList<string> HandlersWithoutResult(Assembly assembly) =>
        [.. TypesOf(assembly)
            .Where(type => type is { IsClass: true, IsAbstract: false } && type.Name.EndsWith("Handler", StringComparison.Ordinal) && !IsJobHandler(type))
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(method => method.Name is "Handle" or "HandleAsync" && !IsResult(Unwrap(method.ReturnType)))
            .Select(method => $"{method.DeclaringType!.FullName}.{method.Name} returns {method.ReturnType.Name}. A handler returns Result or Result<T>.")];

    // A job's handler answers the queue with a job outcome (completed, retry, fail), not a result for a caller.
    private static bool IsJobHandler(Type type) =>
        type.GetInterfaces().Any(contract => contract.IsGenericType && contract.GetGenericTypeDefinition().FullName == "PrismRag.Infrastructure.Jobs.IJobHandler`1");

    private static string? ModuleOf(string assemblyName, string prefix)
    {
        if (!assemblyName.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var rest = assemblyName[prefix.Length..];
        var name = rest.EndsWith(".Contracts", StringComparison.Ordinal) ? rest[..^".Contracts".Length] : rest;
        return Modules.Contains(name) ? name : null;
    }

    private static IEnumerable<Type> TypesOf(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.OfType<Type>();
        }
    }

    private static bool IsCompilerGenerated(MemberInfo member) =>
        member.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) || member.Name.Contains('<', StringComparison.Ordinal);

    private static bool IsAsync(Type type)
    {
        if (type == typeof(Task) || type == typeof(ValueTask))
        {
            return true;
        }

        var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : null;
        return definition == typeof(Task<>) || definition == typeof(ValueTask<>) || definition == typeof(IAsyncEnumerable<>);
    }

    private static Type Unwrap(Type type) =>
        type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Task<>) || type.GetGenericTypeDefinition() == typeof(ValueTask<>))
            ? type.GetGenericArguments()[0]
            : type;

    private static bool IsResult(Type type) =>
        type.FullName == "PrismRag.SharedKernel.Result" || (type.IsGenericType && type.GetGenericTypeDefinition().FullName == "PrismRag.SharedKernel.Result`1");

    private static string Signature(MethodInfo method) =>
        $"{method.Name}({string.Join(",", method.GetParameters().Select(parameter => parameter.ParameterType.Name))})";

    /// <summary>The signatures of the members a type inherits or implements from outside the product.</summary>
    private static HashSet<string> ForeignMembers(Type type, string productPrefix)
    {
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        bool IsForeign(Type candidate) => candidate.Assembly.GetName().Name?.StartsWith(productPrefix, StringComparison.Ordinal) != true;

        foreach (var contract in type.GetInterfaces().Where(IsForeign))
        {
            signatures.UnionWith(contract.GetMethods().Select(Signature));

            // An explicit implementation carries the interface in its name.
            signatures.UnionWith(contract.GetMethods().Select(method => $"{contract.FullName}.{Signature(method)}"));
        }

        for (var parent = type.BaseType; parent is not null; parent = parent.BaseType)
        {
            if (IsForeign(parent))
            {
                signatures.UnionWith(parent.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Where(method => method.IsVirtual).Select(Signature));
            }
        }

        return signatures;
    }
}
