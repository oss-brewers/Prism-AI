using System.Reflection;
using Microsoft.Extensions.Configuration;
using Prism.Gateway.Configuration;

namespace PrismRag.Deployment.Tests;

/// <summary>
/// The keys of Prism Gateway, which runs inside the Prism-RAG hosts and reads its settings under <c>Prism:Gateway:</c>
/// (L11, sections 1 and 2): built from its options type, as the options catalogue is built from Prism-RAG's, so that a
/// deployment asset that configures a connection or a default model names keys the gateway reads. They are kept apart
/// from <see cref="OptionsCatalogue"/>, which documents Prism-RAG's own keys (<c>docs/reference/options.md</c>); the
/// gateway documents its own.
/// </summary>
public static class GatewayOptionsCatalogue
{
    /// <summary>Every key under <c>Prism:Gateway</c>, a <c>*</c> for each segment a deployment names.</summary>
    public static IReadOnlyList<string> Keys { get; } =
        [.. KeysOf(typeof(PrismGatewayOptions), depth: 0).Select(key => $"{PrismGatewayOptions.SectionName}:{key}").Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The key an environment variable sets, such as <c>Prism__Gateway__Connections__main__Provider</c>; null when none does.</summary>
    public static string? Find(string variable)
    {
        var segments = variable.Replace("__", ":", StringComparison.Ordinal).Split(':');
        return Keys.FirstOrDefault(key => key.Split(':') is var pattern
            && pattern.Length == segments.Length
            && pattern.Zip(segments).All(pair => pair.First == "*" ? pair.Second.Length > 0 : string.Equals(pair.First, pair.Second, StringComparison.OrdinalIgnoreCase)));
    }

    private static IEnumerable<string> KeysOf(Type type, int depth)
    {
        if (depth > 6)
        {
            yield break;
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.GetIndexParameters().Length == 0 && property.CanRead))
        {
            var name = property.GetCustomAttribute<ConfigurationKeyNameAttribute>()?.Name ?? property.Name;
            var propertyType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (OptionsCatalogue.IsSimple(propertyType))
            {
                if (property.CanWrite)
                {
                    yield return name;
                }

                continue;
            }

            if (OptionsCatalogue.ElementType(propertyType) is { } element)
            {
                var inner = Nullable.GetUnderlyingType(element) ?? element;
                if (OptionsCatalogue.IsSimple(inner))
                {
                    yield return $"{name}:*";
                }
                else if (OptionsCatalogue.ElementType(inner) is { } nested && OptionsCatalogue.IsSimple(Nullable.GetUnderlyingType(nested) ?? nested))
                {
                    // A dictionary of lists, such as the routes: a name, then an index.
                    yield return $"{name}:*:*";
                }
                else
                {
                    foreach (var key in KeysOf(inner, depth + 1))
                    {
                        yield return $"{name}:*:{key}";
                    }
                }

                continue;
            }

            if (propertyType.IsClass && propertyType != type && propertyType.Namespace?.StartsWith("Prism.Gateway", StringComparison.Ordinal) == true)
            {
                foreach (var key in KeysOf(propertyType, depth + 1))
                {
                    yield return $"{name}:{key}";
                }
            }
        }
    }
}

/// <summary>The keys a deployment asset may give a Prism-RAG container: Prism-RAG's own, and Prism Gateway's.</summary>
public static class DeploymentKeys
{
    /// <summary>Whether an environment variable sets a key a host reads.</summary>
    public static bool IsKnown(string variable) => OptionsCatalogue.Current.Find(variable) is not null || GatewayOptionsCatalogue.Find(variable) is not null;
}
