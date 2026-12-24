using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Prism.Agents.ArchitectureTests;

/// <summary>The rules of design 01, section 3, as functions that return the violations they find, so that each rule can be shown to fail on
/// a deliberate violation (<see cref="RuleSelfTests"/>) as well as to pass on the solution.</summary>
public static partial class Rules
{
    /// <summary>The namespaces of model providers' SDKs and tokenizers, which no public signature may use (decision D14).</summary>
    public static readonly string[] ProviderNamespaces = ["Anthropic", "OpenAI", "OllamaSharp", "Azure.AI.OpenAI", "Microsoft.ML.Tokenizers", "Npgsql", "Docker.DotNet", "ModelContextProtocol"];

    /// <summary>The framework's abstractions: a public type of Prism-Agents may use them, and may not declare its own of the same name or role
    /// (PLT-2; design 01, section 3, rule 6).</summary>
    public static readonly string[] FrameworkAbstractions =
        ["IChatClient", "AIFunction", "AITool", "AIAgent", "AgentSession", "ChatHistoryProvider", "AIContextProvider", "IChatReducer", "IEmbeddingGenerator", "ChatMessage", "ChatOptions", "ChatResponse"];

    /// <summary>Design 01, section 3, rules 1 to 3: the projects and packages a project declares are those of its row.</summary>
    public static IEnumerable<string> References(DeclaredReferences declared, ProjectRule? rule)
    {
        if (rule is null)
        {
            yield return $"{declared.Project} has no row in the reference table (build/dependency-rules.json)";
            yield break;
        }

        foreach (var project in declared.Projects.Where(p => !rule.Projects.Contains(p, StringComparer.Ordinal)))
        {
            yield return $"{declared.Project} references the project {project}, which its row does not allow";
        }

        foreach (var package in declared.Packages.Where(p => !rule.Packages.Any(pattern => SolutionModel.Matches(p, pattern))))
        {
            yield return $"{declared.Project} references the package {package}, which its row does not allow";
        }
    }

    /// <summary>The core references no adapter: the assemblies of Prism-Agents that a core assembly references are core assemblies.</summary>
    public static IEnumerable<string> CoreReferencesNoAdapter(string project, IEnumerable<AssemblyName> references, IReadOnlyCollection<string> core) =>
        references.Select(r => r.Name!).Where(n => n.StartsWith("Prism.Agents", StringComparison.Ordinal) && !core.Contains(n))
            .Select(n => $"the core project {project} references the adapter {n}");

    /// <summary>No project references a provider's SDK or a tokenizer, and a package that belongs to one project is referenced by it only.</summary>
    public static IEnumerable<string> ForbiddenAndOwnedPackages(DeclaredReferences declared, IEnumerable<string> forbidden, IReadOnlyDictionary<string, IReadOnlyList<string>> onlyIn)
    {
        foreach (var package in declared.Packages)
        {
            if (forbidden.Any(f => SolutionModel.Matches(package, f)))
            {
                yield return $"{declared.Project} references {package}: a model provider's SDK or a tokenizer belongs to Prism Gateway (decision D14)";
            }

            foreach (var (pattern, owners) in onlyIn)
            {
                if (SolutionModel.Matches(package, pattern) && !owners.Contains(declared.Project, StringComparer.Ordinal))
                {
                    yield return $"{declared.Project} references {package}, which only {string.Join(", ", owners)} may name";
                }
            }
        }
    }

    /// <summary>PLT-2: no public signature uses a provider's type, and no public type of Prism-Agents stands in for a framework abstraction.</summary>
    public static IEnumerable<string> FrameworkAbstractionsOnly(IEnumerable<Type> publicTypes)
    {
        foreach (var type in publicTypes)
        {
            var name = type.IsGenericType ? type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)] : type.Name;
            if (FrameworkAbstractions.Contains(name, StringComparer.Ordinal) || (type.IsInterface && FrameworkAbstractions.Contains(name.TrimStart('I'), StringComparer.Ordinal)))
            {
                yield return $"{type.FullName} duplicates the framework abstraction {name}";
            }

            foreach (var (member, used) in PublicSurface.SignatureTypes(type))
            {
                foreach (var part in PublicSurface.Flatten(used).Where(t => t.Namespace is { } ns && ProviderNamespaces.Any(p => ns == p || ns.StartsWith(p + ".", StringComparison.Ordinal))))
                {
                    yield return $"{member} uses the provider type {part.FullName}";
                }
            }
        }
    }

    /// <summary>PLT-3: no reflection with non-public binding, no access to internals through the runtime's escape hatches, in source.</summary>
    public static IEnumerable<string> NoFrameworkInternals(string file, string text)
    {
        foreach (var (pattern, what) in new[]
        {
            ("BindingFlags.NonPublic", "reflects over non-public members"),
            ("UnsafeAccessor", "reaches a non-public member with UnsafeAccessor"),
            ("IgnoresAccessChecksTo", "ignores access checks"),
        })
        {
            if (text.Contains(pattern, StringComparison.Ordinal))
            {
                yield return $"{file} {what}";
            }
        }
    }

    /// <summary>PLT-3: internals are visible to the project's own tests only, never to a framework assembly.</summary>
    public static IEnumerable<string> InternalsVisibleOnlyToTests(Assembly assembly) =>
        assembly.GetCustomAttributes<InternalsVisibleToAttribute>().Select(a => a.AssemblyName)
            .Where(n => n != assembly.GetName().Name + ".Tests" && n != "DynamicProxyGenAssembly2")
            .Select(n => $"{assembly.GetName().Name} grants its internals to {n}");

    /// <summary>PLT-4: a packable project references no prerelease package. The suite's own packages (PrismAI.*) are exempt while the
    /// suite itself is a prerelease: they are pinned to the one version of Directory.Build.props.</summary>
    public static IEnumerable<string> NoPrereleasePackages(string project, IEnumerable<(string Id, string Version)> resolved) =>
        resolved.Where(p => p.Version.Contains('-', StringComparison.Ordinal) && !p.Id.StartsWith("PrismAI.", StringComparison.Ordinal))
            .Select(p => $"{project} depends on the prerelease package {p.Id} {p.Version}");

    /// <summary>PLT-4, rule 5: no public signature uses a type or member marked experimental.</summary>
    public static IEnumerable<string> NoExperimentalSurface(IEnumerable<Type> publicTypes)
    {
        foreach (var type in publicTypes)
        {
            if (type.GetCustomAttribute<ExperimentalAttribute>() is { } own)
            {
                yield return $"{type.FullName} is marked experimental ({own.DiagnosticId}) in a package of version 1.0";
            }

            foreach (var (member, used) in PublicSurface.SignatureTypes(type))
            {
                foreach (var part in PublicSurface.Flatten(used).Where(t => t.GetCustomAttribute<ExperimentalAttribute>() is not null))
                {
                    yield return $"{member} uses the experimental type {part.FullName}";
                }
            }
        }
    }

    /// <summary>PLT-4, rule 5: an experimental diagnostic is suppressed only in the adapter files that are listed.</summary>
    public static IEnumerable<string> ExperimentalSuppressions(string file, string text, IReadOnlyCollection<string> allowedFiles) =>
        ExperimentalDiagnostic().IsMatch(text) && !allowedFiles.Any(a => file.Replace('\\', '/').EndsWith(a, StringComparison.Ordinal))
            ? [$"{file} suppresses an experimental diagnostic outside the listed adapter files"]
            : [];

    /// <summary>PLT-7: a public method that returns a task or an asynchronous sequence ends with a cancellation token and is named …Async;
    /// none is async void. Overrides and implementations of a framework member are the framework's shape.</summary>
    public static IEnumerable<string> AsyncSignatures(IEnumerable<Type> publicTypes)
    {
        foreach (var type in publicTypes)
        {
            foreach (var method in PublicSurface.Methods(type))
            {
                var name = $"{type.FullName}.{method.Name}";
                if (method.ReturnType == typeof(void) && method.GetCustomAttribute<AsyncStateMachineAttribute>() is not null)
                {
                    yield return $"{name} is async void";
                }

                if (!IsAsynchronous(method.ReturnType) || IsFrameworkShape(method))
                {
                    continue;
                }

                if (!method.Name.EndsWith("Async", StringComparison.Ordinal))
                {
                    yield return $"{name} returns {method.ReturnType.Name} and is not named …Async";
                }

                var parameters = method.GetParameters();
                if (parameters.Length == 0 || parameters[^1].ParameterType != typeof(CancellationToken))
                {
                    yield return $"{name} returns {method.ReturnType.Name} and does not end with a CancellationToken";
                }
            }
        }
    }

    /// <summary>TEN-3: every method of a store interface takes the tenant, or a declared management scope, first. A property, such as the
    /// store's descriptor, reads no tenant's data and is not an operation (design 03, section 4).</summary>
    public static IEnumerable<string> TenantFirst(IEnumerable<Type> storeInterfaces, Type tenantType, Type? managementScope)
    {
        foreach (var store in storeInterfaces)
        {
            foreach (var method in store.GetMethods().Where(m => !m.IsSpecialName))
            {
                var first = method.GetParameters().FirstOrDefault()?.ParameterType;
                if (first != tenantType && (managementScope is null || first != managementScope))
                {
                    yield return $"{store.Name}.{method.Name} does not take the tenant as its first argument";
                }
            }
        }
    }

    /// <summary>TEN-14: only the listed management readers accept a management scope, and none of them is reachable from the runner.</summary>
    public static IEnumerable<string> ManagementScopeConfined(IEnumerable<Type> publicTypes, Type managementScope, IReadOnlyCollection<string> readers, Type? runner)
    {
        foreach (var type in publicTypes.Where(t => !readers.Contains(t.Name, StringComparer.Ordinal) && t != managementScope))
        {
            foreach (var (member, used) in PublicSurface.SignatureTypes(type).Where(s => PublicSurface.Flatten(s.Type).Contains(managementScope)))
            {
                yield return $"{member} accepts {managementScope.Name}, and {type.Name} is not a management reader";
            }
        }

        if (runner is null)
        {
            yield break;
        }

        foreach (var (member, used) in PublicSurface.SignatureTypes(runner))
        {
            foreach (var reached in PublicSurface.Flatten(used).Where(t => readers.Contains(t.Name, StringComparer.Ordinal) || t == managementScope))
            {
                yield return $"{member} reaches the management reader {reached.Name} from {runner.Name}";
            }
        }
    }

    /// <summary>SEC-5, SBX-1: no source starts a process, loads an assembly or compiles code.</summary>
    /// <summary>The projects that may start a process or load code for a sandbox: the sandbox providers of the reference table, and nothing else
    /// (design 10, section 1; SBX-1). Each is still analysed against the banned symbols, and must exempt itself, call by call, in its own
    /// project file; none exists before WP-6.2.</summary>
    public static readonly string[] SandboxProviders = ["Prism.Agents.Sandbox.Container", "Prism.Agents.Sandbox.Remote", "Prism.Agents.Sandbox.Executor"];

    /// <summary>SBX-1, by project: the violations of <see cref="NoDynamicCode"/> in a project that is not a sandbox provider.</summary>
    /// <param name="project">The project.</param>
    /// <param name="file">The file.</param>
    /// <param name="text">Its text.</param>
    /// <returns>The violations.</returns>
    public static IEnumerable<string> NoDynamicCodeOutsideSandboxProviders(string project, string file, string text) =>
        SandboxProviders.Contains(project, StringComparer.Ordinal) ? [] : NoDynamicCode(file, text).Select(v => $"{project}: {v}");

    /// <summary>The one file that may load an assembly: the command-line tool's loader of a host's composition, which loads the assembly that an
    /// operator names with <c>--host</c> and nothing a model or a request names (design 01, section 3, rule 9: the place that owns it; WP-8.5).</summary>
    public const string HostCompositionLoader = "Prism.Agents.Cli/CliComposition.cs";

    public static IEnumerable<string> NoDynamicCode(string file, string text)
    {
        var loader = file.Replace('\\', '/').EndsWith("/" + HostCompositionLoader, StringComparison.Ordinal);
        foreach (var (pattern, what) in new[]
        {
            ("Process.Start", "starts a process"),
            ("new ProcessStartInfo", "starts a process"),
            ("Assembly.Load", "loads an assembly"),
            ("LoadFromAssemblyPath", "loads an assembly"),
            ("LoadFromStream", "loads an assembly"),
            ("CSharpScript", "compiles code"),
            ("System.Reflection.Emit", "emits code"),
        })
        {
            if (text.Contains(pattern, StringComparison.Ordinal) && !(loader && what == "loads an assembly"))
            {
                yield return $"{file} {what} ({pattern})";
            }
        }
    }

    private static bool IsTestCase(Type? attribute)
    {
        for (; attribute is not null; attribute = attribute.BaseType)
        {
            if (attribute.FullName == "Xunit.FactAttribute")
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAsynchronous(Type type) =>
        type == typeof(Task) || type == typeof(ValueTask)
        || (type.IsGenericType && type.GetGenericTypeDefinition() is var d && (d == typeof(Task<>) || d == typeof(ValueTask<>) || d == typeof(IAsyncEnumerable<>)));

    // An override of a framework type's member, or an implementation of a framework interface, keeps the framework's signature. So does a case
    // of a conformance suite: its shape is the test framework's, and it is named as a sentence (document 00, section 10).
    private static bool IsFrameworkShape(MethodInfo method)
    {
        if (method.GetCustomAttributes().Any(a => IsTestCase(a.GetType())))
        {
            return true;
        }

        if (method.GetBaseDefinition().DeclaringType is { } declaring && declaring != method.DeclaringType && !IsOwn(declaring))
        {
            return true;
        }

        var type = method.DeclaringType!;
        return !type.IsInterface && type.GetInterfaces().Where(i => !IsOwn(i)).Any(i => type.GetInterfaceMap(i).TargetMethods.Contains(method));
    }

    private static bool IsOwn(Type type) => type.Assembly.GetName().Name?.StartsWith("Prism.Agents", StringComparison.Ordinal) == true;

    [GeneratedRegex(@"(#pragma\s+warning\s+disable|SuppressMessage|NoWarn)[^\n]*(MEAI|MAAI|OPENAI|SKEXP)\d{3}")]
    private static partial Regex ExperimentalDiagnostic();
}
