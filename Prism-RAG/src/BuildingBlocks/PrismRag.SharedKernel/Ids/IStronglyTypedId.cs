namespace PrismRag.SharedKernel.Ids;

/// <summary>
/// An identifier with its own type, so that a dataset id cannot be passed where a document id is expected.
/// It wraps a time-ordered GUID and is written as a prefix, an underscore and 32 lower-case hexadecimal
/// digits, for example <c>ds_0193e1c2…</c>. The prefix makes an id recognisable in logs and URLs.
/// </summary>
/// <typeparam name="TSelf">The identifier type itself.</typeparam>
public interface IStronglyTypedId<TSelf>
    where TSelf : struct, IStronglyTypedId<TSelf>
{
    /// <summary>The short lower-case prefix of this kind of id, without the underscore.</summary>
    static abstract string Prefix { get; }

    /// <summary>The underlying value.</summary>
    Guid Value { get; }

    /// <summary>Wraps an existing value, for example one read from storage.</summary>
    static abstract TSelf FromGuid(Guid value);
}
