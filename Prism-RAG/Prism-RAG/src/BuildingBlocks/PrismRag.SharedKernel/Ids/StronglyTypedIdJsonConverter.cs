using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrismRag.SharedKernel.Ids;

/// <summary>Writes a strongly typed id as its text form and reads it back, as a value and as a dictionary key.</summary>
/// <typeparam name="TId">The identifier type.</typeparam>
public sealed class StronglyTypedIdJsonConverter<TId> : JsonConverter<TId>
    where TId : struct, IStronglyTypedId<TId>
{
    /// <inheritdoc />
    public override TId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && StronglyTypedId.TryParse(reader.GetString(), out TId id)
            ? id
            : throw Invalid();

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, TId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(StronglyTypedId.Format(value));
    }

    /// <inheritdoc />
    public override TId ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        StronglyTypedId.TryParse(reader.GetString(), out TId id) ? id : throw Invalid();

    /// <inheritdoc />
    public override void WriteAsPropertyName(Utf8JsonWriter writer, TId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WritePropertyName(StronglyTypedId.Format(value));
    }

    private static JsonException Invalid() =>
        new($"Expected a {typeof(TId).Name}: the text '{TId.Prefix}_' followed by 32 lower-case hexadecimal digits.");
}
