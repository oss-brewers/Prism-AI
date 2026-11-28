using System.Text.Json.Serialization;

namespace PrismRag.SharedKernel.Ids;

/// <summary>The identifier of a conversation. Its text form is <c>conv_</c> followed by 32 lower-case hexadecimal digits.</summary>
[JsonConverter(typeof(StronglyTypedIdJsonConverter<ConversationId>))]
public readonly record struct ConversationId(Guid Value) : IStronglyTypedId<ConversationId>
{
    /// <inheritdoc />
    public static string Prefix => "conv";

    /// <summary>True for <c>default</c>, which identifies nothing.</summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <inheritdoc />
    public static ConversationId FromGuid(Guid value) => new(value);

    /// <summary>A new, time-ordered id.</summary>
    public static ConversationId New() => StronglyTypedId.New<ConversationId>();

    /// <summary>A new id from the given factory, which decides the time the id carries.</summary>
    public static ConversationId New(IdFactory factory) => StronglyTypedId.New<ConversationId>(factory);

    /// <summary>Reads an id from its text form.</summary>
    /// <exception cref="FormatException">The text is not a valid id of this type.</exception>
    public static ConversationId Parse(string text) => StronglyTypedId.Parse<ConversationId>(text);

    /// <summary>Reads an id from its text form. Returns false when the text is not a valid id of this type.</summary>
    public static bool TryParse(string? text, out ConversationId id) => StronglyTypedId.TryParse(text, out id);

    /// <inheritdoc />
    public override string ToString() => StronglyTypedId.Format(this);
}
