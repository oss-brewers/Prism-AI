using System.Text.Json.Serialization;

namespace PrismRag.SharedKernel.Ids;

/// <summary>The identifier of a user. Its text form is <c>usr_</c> followed by 32 lower-case hexadecimal digits.</summary>
[JsonConverter(typeof(StronglyTypedIdJsonConverter<UserId>))]
public readonly record struct UserId(Guid Value) : IStronglyTypedId<UserId>
{
    /// <inheritdoc />
    public static string Prefix => "usr";

    /// <summary>True for <c>default</c>, which identifies nothing.</summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <inheritdoc />
    public static UserId FromGuid(Guid value) => new(value);

    /// <summary>A new, time-ordered id.</summary>
    public static UserId New() => StronglyTypedId.New<UserId>();

    /// <summary>A new id from the given factory, which decides the time the id carries.</summary>
    public static UserId New(IdFactory factory) => StronglyTypedId.New<UserId>(factory);

    /// <summary>Reads an id from its text form.</summary>
    /// <exception cref="FormatException">The text is not a valid id of this type.</exception>
    public static UserId Parse(string text) => StronglyTypedId.Parse<UserId>(text);

    /// <summary>Reads an id from its text form. Returns false when the text is not a valid id of this type.</summary>
    public static bool TryParse(string? text, out UserId id) => StronglyTypedId.TryParse(text, out id);

    /// <inheritdoc />
    public override string ToString() => StronglyTypedId.Format(this);
}
