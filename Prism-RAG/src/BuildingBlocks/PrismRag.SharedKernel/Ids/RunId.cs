using System.Text.Json.Serialization;

namespace PrismRag.SharedKernel.Ids;

/// <summary>The identifier of a workflow run (an agent run, an ingestion run or a compilation run). Its text form is <c>run_</c> followed by 32 lower-case hexadecimal digits.</summary>
[JsonConverter(typeof(StronglyTypedIdJsonConverter<RunId>))]
public readonly record struct RunId(Guid Value) : IStronglyTypedId<RunId>
{
    /// <inheritdoc />
    public static string Prefix => "run";

    /// <summary>True for <c>default</c>, which identifies nothing.</summary>
    public bool IsEmpty => Value == Guid.Empty;

    /// <inheritdoc />
    public static RunId FromGuid(Guid value) => new(value);

    /// <summary>A new, time-ordered id.</summary>
    public static RunId New() => StronglyTypedId.New<RunId>();

    /// <summary>A new id from the given factory, which decides the time the id carries.</summary>
    public static RunId New(IdFactory factory) => StronglyTypedId.New<RunId>(factory);

    /// <summary>Reads an id from its text form.</summary>
    /// <exception cref="FormatException">The text is not a valid id of this type.</exception>
    public static RunId Parse(string text) => StronglyTypedId.Parse<RunId>(text);

    /// <summary>Reads an id from its text form. Returns false when the text is not a valid id of this type.</summary>
    public static bool TryParse(string? text, out RunId id) => StronglyTypedId.TryParse(text, out id);

    /// <inheritdoc />
    public override string ToString() => StronglyTypedId.Format(this);
}
