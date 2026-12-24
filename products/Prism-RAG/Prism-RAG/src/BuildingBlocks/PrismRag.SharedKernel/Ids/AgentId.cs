using System.Text.Json.Serialization;

namespace PrismRag.SharedKernel.Ids;

/// <summary>The identifier of an agent. Its text form is <c>agt_</c> followed by 32 lower-case hexadecimal digits.</summary>
[JsonConverter(typeof(StronglyTypedIdJsonConverter<AgentId>))]
public readonly record struct AgentId(Guid Value) : IStronglyTypedId<AgentId>
{
    /// <inheritdoc />
    public static string Prefix => "agt";

    /// <summary>True for <c>default</c>, which identifies nothing.</summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <inheritdoc />
    public static AgentId FromGuid(Guid value) => new(value);

    /// <summary>A new, time-ordered id.</summary>
    public static AgentId New() => StronglyTypedId.New<AgentId>();

    /// <summary>A new id from the given factory, which decides the time the id carries.</summary>
    public static AgentId New(IdFactory factory) => StronglyTypedId.New<AgentId>(factory);

    /// <summary>Reads an id from its text form.</summary>
    /// <exception cref="FormatException">The text is not a valid id of this type.</exception>
    public static AgentId Parse(string text) => StronglyTypedId.Parse<AgentId>(text);

    /// <summary>Reads an id from its text form. Returns false when the text is not a valid id of this type.</summary>
    public static bool TryParse(string? text, out AgentId id) => StronglyTypedId.TryParse(text, out id);

    /// <inheritdoc />
    public override string ToString() => StronglyTypedId.Format(this);
}
