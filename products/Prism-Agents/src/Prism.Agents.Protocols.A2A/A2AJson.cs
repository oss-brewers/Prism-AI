using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using A2A;

namespace Prism.Agents.Protocols.A2A;

/// <summary>The JSON of the protocol's bodies: the SDK's options, with the reflection resolver after its own for the values this package adds.</summary>
internal static class A2AJson
{
    /// <summary>The options.</summary>
    public static JsonSerializerOptions Options { get; } = new(A2AJsonUtilities.DefaultOptions)
    {
        TypeInfoResolver = JsonTypeInfoResolver.Combine(A2AJsonUtilities.DefaultOptions.TypeInfoResolver, new DefaultJsonTypeInfoResolver()),
    };

    /// <summary>A text as a JSON value.</summary>
    public static JsonElement Value(string text) => JsonSerializer.SerializeToElement(text, Options);

    /// <summary>A number as a JSON value.</summary>
    public static JsonElement Value(decimal number) => JsonSerializer.SerializeToElement(number, Options);
}
