using System.Text.Json.Serialization;

namespace PrismRag.SharedKernel.Ids;

/// <summary>The identifier of a dataset. Its text form is <c>ds_</c> followed by 32 lower-case hexadecimal digits.</summary>
[JsonConverter(typeof(StronglyTypedIdJsonConverter<DatasetId>))]
public readonly record struct DatasetId(Guid Value) : IStronglyTypedId<DatasetId>
{
    /// <inheritdoc />
    public static string Prefix => "ds";

    /// <summary>True for <c>default</c>, which identifies nothing.</summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <inheritdoc />
    public static DatasetId FromGuid(Guid value) => new(value);

    /// <summary>A new, time-ordered id.</summary>
    public static DatasetId New() => StronglyTypedId.New<DatasetId>();

    /// <summary>A new id from the given factory, which decides the time the id carries.</summary>
    public static DatasetId New(IdFactory factory) => StronglyTypedId.New<DatasetId>(factory);

    /// <summary>Reads an id from its text form.</summary>
    /// <exception cref="FormatException">The text is not a valid id of this type.</exception>
    public static DatasetId Parse(string text) => StronglyTypedId.Parse<DatasetId>(text);

    /// <summary>Reads an id from its text form. Returns false when the text is not a valid id of this type.</summary>
    public static bool TryParse(string? text, out DatasetId id) => StronglyTypedId.TryParse(text, out id);

    /// <inheritdoc />
    public override string ToString() => StronglyTypedId.Format(this);
}
