using System.Text.Json.Serialization;

namespace PrismRag.SharedKernel.Ids;

/// <summary>The identifier of a document. Its text form is <c>doc_</c> followed by 32 lower-case hexadecimal digits.</summary>
[JsonConverter(typeof(StronglyTypedIdJsonConverter<DocumentId>))]
public readonly record struct DocumentId(Guid Value) : IStronglyTypedId<DocumentId>
{
    /// <inheritdoc />
    public static string Prefix => "doc";

    /// <summary>True for <c>default</c>, which identifies nothing.</summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <inheritdoc />
    public static DocumentId FromGuid(Guid value) => new(value);

    /// <summary>A new, time-ordered id.</summary>
    public static DocumentId New() => StronglyTypedId.New<DocumentId>();

    /// <summary>A new id from the given factory, which decides the time the id carries.</summary>
    public static DocumentId New(IdFactory factory) => StronglyTypedId.New<DocumentId>(factory);

    /// <summary>Reads an id from its text form.</summary>
    /// <exception cref="FormatException">The text is not a valid id of this type.</exception>
    public static DocumentId Parse(string text) => StronglyTypedId.Parse<DocumentId>(text);

    /// <summary>Reads an id from its text form. Returns false when the text is not a valid id of this type.</summary>
    public static bool TryParse(string? text, out DocumentId id) => StronglyTypedId.TryParse(text, out id);

    /// <inheritdoc />
    public override string ToString() => StronglyTypedId.Format(this);
}
