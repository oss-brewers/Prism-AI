using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace PrismRag.Deployment.Tests.Compliance;

/// <summary>A test class of a compiled test assembly: its project, its name, its test methods (inherited ones included) and its tiers.</summary>
/// <param name="Project">The test project, such as <c>PrismRag.Security.Tests</c>.</param>
/// <param name="FullName">The class's name with its namespace, which a filter of the test platform takes.</param>
/// <param name="Methods">The names of its methods marked <c>[Fact]</c> or <c>[Theory]</c>, declared or inherited.</param>
/// <param name="Categories">Its tiers: the assembly's <c>Category</c> trait, or the class's own when it has one.</param>
public sealed record CompiledTestClass(string Project, string FullName, IReadOnlySet<string> Methods, IReadOnlyList<string> Categories)
{
    /// <summary>The class's name without its namespace.</summary>
    public string Name => FullName[(FullName.LastIndexOf('.', StringComparison.Ordinal) + 1)..];
}

/// <summary>
/// The test classes of the compiled test assemblies (WP-10.7): read from each project's output folder
/// (<c>tests/&lt;project&gt;/bin/&lt;configuration&gt;/&lt;framework&gt;/&lt;project&gt;.dll</c>) with the metadata reader, without
/// loading them, so that the evidence pack's links are checked against what was built rather than against the sources. A
/// class's test methods include those of its base classes, in its own assembly or in one beside it (the conformance kits).
/// </summary>
public static class TestCatalogue
{
    private static readonly HashSet<string> _testAttributes = new(StringComparer.Ordinal) { "FactAttribute", "TheoryAttribute" };

    /// <summary>The configuration and target framework these tests were built for, from their own output folder.</summary>
    public static (string Configuration, string Framework) OwnBuild()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return (folder.Parent!.Name, folder.Name);
    }

    /// <summary>The test classes of one project's compiled assembly; null when the project was not built.</summary>
    public static IReadOnlyList<CompiledTestClass>? Load(string solution, string project, string configuration, string framework)
    {
        var path = Path.Combine(solution, "tests", project, "bin", configuration, framework, project + ".dll");
        if (!File.Exists(path))
        {
            return null;
        }

        using var assemblies = new AssemblySet(Path.GetDirectoryName(path)!);
        var assembly = assemblies.Get(project)!;
        var reader = assembly.Reader;
        var assemblyCategories = Categories(reader, reader.GetAssemblyDefinition().GetCustomAttributes(), "TraitAttribute");
        var classes = new List<CompiledTestClass>();
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            var name = reader.GetString(type.Name);
            if (name.StartsWith('<', StringComparison.Ordinal) || (type.Attributes & System.Reflection.TypeAttributes.Abstract) != 0 || (type.Attributes & System.Reflection.TypeAttributes.Interface) != 0)
            {
                continue;
            }

            var methods = new HashSet<string>(StringComparer.Ordinal);
            assemblies.CollectTestMethods(assembly, handle, methods, depth: 0);
            if (methods.Count == 0)
            {
                continue;
            }

            var own = Categories(reader, type.GetCustomAttributes(), "TraitAttribute");
            classes.Add(new CompiledTestClass(project, FullName(reader, type), methods, own.Count > 0 ? own : assemblyCategories));
        }

        return classes;
    }

    private static string FullName(MetadataReader reader, TypeDefinition type)
    {
        var name = reader.GetString(type.Name);
        var declaring = type.GetDeclaringType();
        if (!declaring.IsNil)
        {
            return FullName(reader, reader.GetTypeDefinition(declaring)) + "+" + name;
        }

        var space = reader.GetString(type.Namespace);
        return space.Length == 0 ? name : space + "." + name;
    }

    // The values of the Category traits among the attributes, of the assembly or of a class: TraitAttribute("Category", x).
    private static List<string> Categories(MetadataReader reader, CustomAttributeHandleCollection attributes, string attributeName)
    {
        var categories = new List<string>();
        foreach (var handle in attributes)
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (AttributeName(reader, attribute) != attributeName)
            {
                continue;
            }

            var blob = reader.GetBlobReader(attribute.Value);
            if (blob.Length < 2 || blob.ReadUInt16() != 1)
            {
                continue;
            }

            if (blob.ReadSerializedString() == "Category" && blob.ReadSerializedString() is { } category)
            {
                categories.Add(category);
            }
        }

        return categories;
    }

    private static string? AttributeName(MetadataReader reader, CustomAttribute attribute) => attribute.Constructor.Kind switch
    {
        HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent switch
        {
            { Kind: HandleKind.TypeReference } parent => reader.GetString(reader.GetTypeReference((TypeReferenceHandle)parent).Name),
            { Kind: HandleKind.TypeDefinition } parent => reader.GetString(reader.GetTypeDefinition((TypeDefinitionHandle)parent).Name),
            _ => null,
        },
        HandleKind.MethodDefinition => reader.GetString(reader.GetTypeDefinition(reader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType()).Name),
        _ => null,
    };

    /// <summary>An assembly's file and its reader, kept open while the catalogue reads it.</summary>
    private sealed class LoadedAssembly(PEReader file) : IDisposable
    {
        public MetadataReader Reader { get; } = file.GetMetadataReader();

        public void Dispose() => file.Dispose();
    }

    /// <summary>The assemblies of one output folder, opened as a base class leads to them.</summary>
    private sealed class AssemblySet(string folder) : IDisposable
    {
        private readonly Dictionary<string, LoadedAssembly?> _open = new(StringComparer.OrdinalIgnoreCase);

        public LoadedAssembly? Get(string name)
        {
            if (!_open.TryGetValue(name, out var assembly))
            {
                var path = Path.Combine(folder, name + ".dll");
                _open[name] = assembly = File.Exists(path) ? new LoadedAssembly(new PEReader(File.OpenRead(path))) : null;
            }

            return assembly;
        }

        public void CollectTestMethods(LoadedAssembly assembly, TypeDefinitionHandle handle, HashSet<string> methods, int depth)
        {
            if (depth > 8)
            {
                return;
            }

            var reader = assembly.Reader;
            var type = reader.GetTypeDefinition(handle);
            foreach (var methodHandle in type.GetMethods())
            {
                var method = reader.GetMethodDefinition(methodHandle);
                if (method.GetCustomAttributes().Any(attribute => AttributeName(reader, reader.GetCustomAttribute(attribute)) is { } name && _testAttributes.Contains(name)))
                {
                    methods.Add(reader.GetString(method.Name));
                }
            }

            if (Resolve(assembly, type.BaseType) is ({ } baseAssembly, { } baseHandle))
            {
                CollectTestMethods(baseAssembly, baseHandle, methods, depth + 1);
            }
        }

        public void Dispose()
        {
            foreach (var assembly in _open.Values)
            {
                assembly?.Dispose();
            }
        }

        // The definition a base type handle leads to: in the same assembly, in an assembly of the folder, or the generic
        // type an instantiation is of. Null for a type outside the folder (the framework's).
        private (LoadedAssembly? Assembly, TypeDefinitionHandle? Handle) Resolve(LoadedAssembly assembly, EntityHandle handle)
        {
            var reader = assembly.Reader;
            switch (handle.Kind)
            {
                case HandleKind.TypeDefinition:
                    return (assembly, (TypeDefinitionHandle)handle);
                case HandleKind.TypeSpecification:
                    var blob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)handle).Signature);
                    if (blob.ReadSignatureHeader().RawValue != (byte)SignatureTypeCode.GenericTypeInstance)
                    {
                        return (null, null);
                    }

                    blob.ReadByte(); // class or value type
                    return Resolve(assembly, blob.ReadTypeHandle());
                case HandleKind.TypeReference:
                    var reference = reader.GetTypeReference((TypeReferenceHandle)handle);
                    if (reference.ResolutionScope.Kind != HandleKind.AssemblyReference)
                    {
                        return (null, null);
                    }

                    var scope = reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)reference.ResolutionScope).Name);
                    if (!scope.StartsWith("PrismRag.", StringComparison.Ordinal) || Get(scope) is not { } other)
                    {
                        return (null, null);
                    }

                    var name = reader.GetString(reference.Name);
                    var space = reader.GetString(reference.Namespace);
                    foreach (var candidate in other.Reader.TypeDefinitions)
                    {
                        var definition = other.Reader.GetTypeDefinition(candidate);
                        if (other.Reader.GetString(definition.Name) == name && other.Reader.GetString(definition.Namespace) == space)
                        {
                            return (other, candidate);
                        }
                    }

                    return (null, null);
                default:
                    return (null, null);
            }
        }
    }
}
