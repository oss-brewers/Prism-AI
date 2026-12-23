using System.Text.Json;
using System.Text.Json.Serialization;

namespace Prism.Agents;

/// <summary>Writes an identifier as its text and reads it back, rejecting an invalid form with the reason; also as a property name.</summary>
internal abstract class IdentifierJsonConverter<T> : JsonConverter<T>
    where T : struct
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String ? Parse(reader.GetString()) : throw new JsonException($"A {typeof(T).Name} is written as a JSON string.");

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(Format(value));

    public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => Parse(reader.GetString());

    public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WritePropertyName(Format(value));

    protected abstract bool TryParse(string? text, out T value, out string? reason);

    protected abstract string Format(T value);

    private T Parse(string? text) => TryParse(text, out var value, out var reason) ? value : throw new JsonException(reason);
}
