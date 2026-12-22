using System.Text.Json.Serialization;

namespace PrismRag.SharedKernel.Ids;

/// <summary>The identifier of a workspace. Its text form is <c>ws_</c> followed by 32 lower-case hexadecimal digits.</summary>
[JsonConverter(typeof(StronglyTypedIdJsonConverter<WorkspaceId>))]
public readonly record struct WorkspaceId(Guid Value) : IStronglyTypedId<WorkspaceId>
{
    /// <inheritdoc />
    public static string Prefix => "ws";

    /// <summary>True for <c>default</c>, which identifies nothing.</summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <inheritdoc />
    public static WorkspaceId FromGuid(Guid value) => new(value);

    /// <summary>A new, time-ordered id.</summary>
    public static WorkspaceId New() => StronglyTypedId.New<WorkspaceId>();

    /// <summary>A new id from the given factory, which decides the time the id carries.</summary>
    public static WorkspaceId New(IdFactory factory) => StronglyTypedId.New<WorkspaceId>(factory);

    /// <summary>Reads an id from its text form.</summary>
    /// <exception cref="FormatException">The text is not a valid id of this type.</exception>
    public static WorkspaceId Parse(string text) => StronglyTypedId.Parse<WorkspaceId>(text);

    /// <summary>Reads an id from its text form. Returns false when the text is not a valid id of this type.</summary>
    public static bool TryParse(string? text, out WorkspaceId id) => StronglyTypedId.TryParse(text, out id);

    /// <inheritdoc />
    public override string ToString() => StronglyTypedId.Format(this);
}
