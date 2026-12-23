namespace Prism.Agents;

/// <summary>The JSON form of a <see cref="FileId"/>: its text.</summary>
internal sealed class FileIdJsonConverter : IdentifierJsonConverter<FileId>
{
    protected override bool TryParse(string? text, out FileId value, out string? reason)
    {
        reason = FileId.Check(text);
        value = reason is null ? new(text!) : default;
        return reason is null;
    }

    protected override string Format(FileId value) => value.Value;
}
