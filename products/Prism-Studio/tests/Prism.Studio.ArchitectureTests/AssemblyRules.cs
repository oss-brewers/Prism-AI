using System.Reflection;

namespace Prism.Studio.ArchitectureTests;

/// <summary>The rules that only the built assemblies show (design 01, section 3, rules 7 and 9; STU-PLT-1).</summary>
public static class AssemblyRules
{
    /// <summary>What Studio never is (STU-PLT-1): a model client, an embedding generator, an agent run loop or durable run host, a sandbox, or a
    /// search index. Matched by the type's name so that the rule needs none of those packages to hold.</summary>
    public static readonly string[] ForbiddenInterfaces =
    [
        "Microsoft.Extensions.AI.IChatClient",
        "Microsoft.Extensions.AI.IEmbeddingGenerator`2",
        "Prism.Agents.IAgentRunner",
        "Prism.Agents.IRunHost",
        "Prism.Agents.Sandbox.ISandboxProvider",
        "Prism.Workflows.Abstractions.IWorkflowRunner",
    ];

    /// <summary>Base classes with the same meaning: a vector store or one of its collections.</summary>
    public static readonly string[] ForbiddenBaseTypes =
    [
        "Microsoft.Agents.AI.AIAgent",
        "Microsoft.Extensions.VectorData.VectorStore",
        "Microsoft.Extensions.VectorData.VectorStoreCollection`2",
    ];

    /// <summary>Namespaces a domain type must not touch (rule 9).</summary>
    public static readonly string[] ForbiddenInDomain = ["Microsoft.AspNetCore", "Microsoft.EntityFrameworkCore", "Prism.Agents", "Prism.Workflows", "Prism.Gateway", "Npgsql"];

    /// <summary>Every Prism.Studio assembly beside this test, test assemblies excepted.</summary>
    public static IReadOnlyList<Assembly> StudioAssemblies() =>
        Directory.EnumerateFiles(AppContext.BaseDirectory, "Prism.Studio.*.dll")
            .Where(f => !Path.GetFileNameWithoutExtension(f).EndsWith("Tests", StringComparison.Ordinal))
            .Select(f => Assembly.LoadFrom(f))
            .ToList();

    public static IEnumerable<Type> TypesOf(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.Where(t => t is not null)!;
        }
    }

    private static string? NameOf(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition() is { } definition ? definition.FullName : type.FullName;

    /// <summary>Rule 7, as the assemblies show it.</summary>
    public static IEnumerable<string> StudioRunsNothing(IEnumerable<Assembly> assemblies)
    {
        foreach (var type in assemblies.SelectMany(TypesOf))
        {
            foreach (var implemented in SafeInterfaces(type))
            {
                if (ForbiddenInterfaces.Contains(NameOf(implemented)))
                {
                    yield return $"{type.FullName} implements {NameOf(implemented)}: Studio runs nothing of its own (STU-PLT-1)";
                }
            }

            for (var baseType = SafeBase(type); baseType is not null; baseType = SafeBase(baseType))
            {
                if (ForbiddenBaseTypes.Contains(NameOf(baseType)))
                {
                    yield return $"{type.FullName} derives from {NameOf(baseType)}: Studio has no agent loop and no search index of its own (STU-PLT-1)";
                }
            }
        }
    }

    /// <summary>Rule 9: types of a Domain namespace reference neither a web framework, an ORM nor a component, in their fields, properties,
    /// constructors and methods.</summary>
    public static IEnumerable<string> DomainIsPlain(IEnumerable<Assembly> assemblies)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var type in assemblies.SelectMany(TypesOf).Where(t => t.Namespace is { } ns && (ns.EndsWith(".Domain", StringComparison.Ordinal) || ns.Contains(".Domain.", StringComparison.Ordinal))))
        {
            var used = new List<Type>();
            used.AddRange(type.GetFields(all).Select(f => f.FieldType));
            used.AddRange(type.GetProperties(all).Select(p => p.PropertyType));
            foreach (var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
            {
                used.AddRange(method.GetParameters().Select(p => p.ParameterType));
                if (method is MethodInfo info)
                {
                    used.Add(info.ReturnType);
                }
            }

            if (SafeBase(type) is { } baseType)
            {
                used.Add(baseType);
            }

            used.AddRange(SafeInterfaces(type));
            foreach (var bad in used.SelectMany(Flatten).Where(t => t.Namespace is { } ns && ForbiddenInDomain.Any(f => ns == f || ns.StartsWith(f + ".", StringComparison.Ordinal))).Distinct())
            {
                yield return $"the domain type {type.FullName} uses {bad.FullName}";
            }
        }
    }

    private static IEnumerable<Type> Flatten(Type type)
    {
        yield return type;
        if (type.HasElementType && type.GetElementType() is { } element)
        {
            foreach (var t in Flatten(element))
            {
                yield return t;
            }
        }

        if (type.IsGenericType)
        {
            foreach (var t in type.GetGenericArguments().SelectMany(Flatten))
            {
                yield return t;
            }
        }
    }

    private static Type[] SafeInterfaces(Type type)
    {
        try
        {
            return type.GetInterfaces();
        }
        catch (TypeLoadException)
        {
            return [];
        }
    }

    private static Type? SafeBase(Type type)
    {
        try
        {
            return type.BaseType;
        }
        catch (TypeLoadException)
        {
            return null;
        }
    }
}
