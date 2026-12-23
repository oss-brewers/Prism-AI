using System.Reflection;

namespace Prism.Agents.ArchitectureTests;

/// <summary>The public surface of assemblies, by reflection, for the signature rules (WP-0.4).</summary>
public static class PublicSurface
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    /// <summary>Every public type.</summary>
    public static IEnumerable<Type> Types(IEnumerable<Assembly> assemblies) => assemblies.SelectMany(a => a.GetExportedTypes());

    /// <summary>Every public or protected method a type declares, accessors and compiler-generated members left out.</summary>
    public static IEnumerable<MethodInfo> Methods(Type type) =>
        type.GetMethods(Declared | BindingFlags.NonPublic).Where(m => (m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly) && !m.IsSpecialName
            && m.GetCustomAttribute<System.Runtime.CompilerServices.CompilerGeneratedAttribute>() is null);

    /// <summary>Every type that appears in a public signature of a type: base, interfaces, fields, properties, method parameters and returns,
    /// generic arguments included.</summary>
    public static IEnumerable<(string Member, Type Type)> SignatureTypes(Type type)
    {
        if (type.BaseType is { } baseType)
        {
            yield return ($"{type.FullName} : base", baseType);
        }

        foreach (var implemented in type.GetInterfaces())
        {
            yield return ($"{type.FullName} : interface", implemented);
        }

        foreach (var property in type.GetProperties(Declared))
        {
            yield return ($"{type.FullName}.{property.Name}", property.PropertyType);
        }

        foreach (var field in type.GetFields(Declared))
        {
            yield return ($"{type.FullName}.{field.Name}", field.FieldType);
        }

        foreach (var method in Methods(type).Concat<MethodBase>(type.GetConstructors(Declared)))
        {
            if (method is MethodInfo info)
            {
                yield return ($"{type.FullName}.{method.Name}", info.ReturnType);
            }

            foreach (var parameter in method.GetParameters())
            {
                yield return ($"{type.FullName}.{method.Name}({parameter.Name})", parameter.ParameterType);
            }
        }
    }

    /// <summary>A type and every type it is made of: element types and generic arguments.</summary>
    public static IEnumerable<Type> Flatten(Type type)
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
            foreach (var argument in type.GetGenericArguments().Where(a => !a.IsGenericParameter))
            {
                foreach (var t in Flatten(argument))
                {
                    yield return t;
                }
            }
        }
    }
}
