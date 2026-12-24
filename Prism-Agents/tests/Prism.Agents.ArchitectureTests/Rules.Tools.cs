using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Extensions.AI;

namespace Prism.Agents.ArchitectureTests;

/// <summary>The rule of the single tool invoker (plan 03, exit criterion 1; WP-2.2): no type of a source project but the tool pipeline calls a
/// tool's function, so that no call escapes screening, the journal and the audit record.</summary>
public static partial class Rules
{
    /// <summary>The types that may call <see cref="AIFunction.InvokeAsync"/>: the tool pipeline, and the suite <c>TCK-TOOL</c>, which tests a
    /// provider's functions outside a run and is test code that an adapter's test project runs (WP-2.3; STATUS.md, section 4).</summary>
    public static readonly string[] ToolInvokers = ["Prism.Agents.Tools.Pipeline.ToolCallPipeline", "Prism.Agents.Conformance.Tools.ToolProviderConformanceTests`1"];

    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => o.Value);

    /// <summary>Every method of the assemblies that calls <see cref="AIFunction.InvokeAsync"/> outside the allowed types. A method of a nested
    /// type, such as an async state machine or a lambda's closure, counts as its outermost type's.</summary>
    /// <param name="assemblies">The assemblies.</param>
    /// <param name="allowed">The full names of the types that may call it.</param>
    /// <returns>The violations, as <c>type.method</c>.</returns>
    public static IEnumerable<string> SingleToolInvoker(IEnumerable<Assembly> assemblies, IReadOnlyCollection<string> allowed)
    {
        var target = typeof(AIFunction).GetMethod(nameof(AIFunction.InvokeAsync))!;
        foreach (var type in assemblies.SelectMany(LoadableTypes))
        {
            var owner = type;
            while (owner.DeclaringType is { } outer)
            {
                owner = outer;
            }

            if (allowed.Contains(owner.FullName, StringComparer.Ordinal))
            {
                continue;
            }

            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
            foreach (var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
            {
                if (Calls(method, target))
                {
                    yield return $"{type.FullName}.{method.Name}";
                }
            }
        }
    }

    private static IEnumerable<Type> LoadableTypes(Assembly assembly)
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

    // Walks the method's IL by its opcodes, and resolves the operand of each call to see whether it is the target.
    private static bool Calls(MethodBase method, MethodInfo target)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
        {
            return false;
        }

        var position = 0;
        while (position < il.Length)
        {
            short value = il[position] == 0xFE && position + 1 < il.Length ? (short)(0xFE00 | il[position + 1]) : il[position];
            if (!OpCodesByValue.TryGetValue(value, out var opcode))
            {
                return false;
            }

            position += opcode.Size;
            if ((opcode == OpCodes.Call || opcode == OpCodes.Callvirt) && position + 4 <= il.Length)
            {
                var token = BitConverter.ToInt32(il, position);
                try
                {
                    var called = method.Module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(), method.IsGenericMethod ? method.GetGenericArguments() : null);
                    if (called is MethodInfo info && info.Name == target.Name && info.DeclaringType == target.DeclaringType)
                    {
                        return true;
                    }
                }
                catch (ArgumentException)
                {
                    // A token of a generic context the resolver cannot bind is not the target, which is not generic.
                }
            }

            position += Operand(opcode, il, position);
        }

        return false;
    }

    private static int Operand(OpCode opcode, byte[] il, int position) => opcode.OperandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, position)),
        _ => 4,
    };
}
