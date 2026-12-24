using System.Text.Json.Serialization;

namespace PrismRag.SharedKernel.Ids;

/// <summary>The identifier of an assistant. Its text form is <c>ast_</c> followed by 32 lower-case hexadecimal digits.</summary>
[JsonConverter(typeof(StronglyTypedIdJsonConverter<AssistantId>))]
public readonly record struct AssistantId(Guid Value) : IStronglyTypedId<AssistantId>
{
    /// <inheritdoc />
    public static string Prefix => "ast";

    /// <summary>True for <c>default</c>, which identifies nothing.</summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <inheritdoc />
    public static AssistantId FromGuid(Guid value) => new(value);

    /// <summary>A new, time-ordered id.</summary>
    public static AssistantId New() => StronglyTypedId.New<AssistantId>();

    /// <summary>A new id from the given factory, which decides the time the id carries.</summary>
    public static AssistantId New(IdFactory factory) => StronglyTypedId.New<AssistantId>(factory);

    /// <summary>Reads an id from its text form.</summary>
    /// <exception cref="FormatException">The text is not a valid id of this type.</exception>
    public static AssistantId Parse(string text) => StronglyTypedId.Parse<AssistantId>(text);

    /// <summary>Reads an id from its text form. Returns false when the text is not a valid id of this type.</summary>
    public static bool TryParse(string? text, out AssistantId id) => StronglyTypedId.TryParse(text, out id);

    /// <inheritdoc />
    public override string ToString() => StronglyTypedId.Format(this);
}
