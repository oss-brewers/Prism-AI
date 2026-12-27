using System.Text.Json;

namespace Prism.Studio.Canvas.Tests.References;

/// <summary>JSON values for the tests (moved with the canvas tests' harness).</summary>
internal static class J
{
    public static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static JsonElement Of(object? value) => JsonSerializer.SerializeToElement(value);
}
