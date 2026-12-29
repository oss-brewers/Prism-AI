namespace Prism.Studio.Design;

/// <summary>The kinds of resource the Design module owns, as permissions and grants name them (L08, section 3).</summary>
public static class DesignResources
{
    /// <summary>A solution.</summary>
    public const string Solution = "solution";

    /// <summary>A design of a solution.</summary>
    public const string Design = "design";

    /// <summary>Every kind of resource the module owns, in the order the permission catalogue lists them.</summary>
    public static IReadOnlyList<string> All { get; } = [Solution, Design];

    /// <summary>Whether a resource kind is one the Design module owns.</summary>
    public static bool Owns(string kind) => All.Contains(kind, StringComparer.Ordinal);
}
