using MimeKit;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using MimeParserOptions = MimeKit.ParserOptions;

namespace PrismRag.Plugins.Parsing.Email;

/// <summary>
/// Internet messages (.eml) through MimeKit, whose parser tolerates malformed MIME: a broken boundary or header still
/// gives the parts it can find. An attached message (<c>message/rfc822</c>) is read as a message of its own.
/// </summary>
/// <param name="services">Where the parsers of the attachments are found.</param>
/// <param name="blobs">Where the inline images go.</param>
public sealed class EmlParser(IServiceProvider services, IBlobStore blobs) : EmailParserBase(services, blobs)
{
    /// <inheritdoc />
    public override ParserDescriptor Descriptor { get; } = new()
    {
        Id = "email.eml",
        DisplayName = "Email (EML)",
        Version = "1.0",
        Formats = ["eml"],
    };

    /// <summary>A MIME message as the email parsers read it.</summary>
    public static EmailMessage Convert(MimeMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var attachments = new List<EmailAttachment>();
        var index = 0;
        foreach (var entity in Parts(message.Body))
        {
            index++;
            switch (entity)
            {
                case MessagePart { Message: { } attached } part:
                    attachments.Add(new EmailAttachment(Name(part, index, "eml"), "message/rfc822", ReadOnlyMemory<byte>.Empty, Message: Convert(attached)));
                    break;
                case MimePart part when part.IsAttachment || (part.ContentType.MediaType.Equals("image", StringComparison.OrdinalIgnoreCase) && part.ContentId is not null):
                    using (var content = new MemoryStream())
                    {
                        part.Content?.DecodeTo(content);
                        var inline = !part.IsAttachment || part.ContentDisposition?.Disposition == ContentDisposition.Inline;
                        attachments.Add(new EmailAttachment(Name(part, index, part.ContentType.MediaSubtype), part.ContentType.MimeType, content.ToArray(), inline && part.ContentType.MediaType.Equals("image", StringComparison.OrdinalIgnoreCase)));
                    }

                    break;
            }
        }

        return new EmailMessage
        {
            Subject = message.Subject,
            From = Addresses(message.From),
            To = Addresses(message.To),
            Cc = Addresses(message.Cc),
            Date = message.Date == DateTimeOffset.MinValue ? null : message.Date,
            HtmlBody = message.HtmlBody,
            TextBody = message.TextBody,
            Attachments = attachments,
        };
    }

    /// <inheritdoc />
    protected override EmailMessage Read(byte[] content)
    {
        using var stream = new MemoryStream(content, writable: false);
        MimeMessage message;
        try
        {
            message = MimeMessage.Load(new MimeParserOptions { AddressParserComplianceMode = RfcComplianceMode.Looser, ParameterComplianceMode = RfcComplianceMode.Looser }, stream);
        }
        catch (FormatException exception)
        {
            throw new PermanentPortException($"The file is not an email message that can be read: {exception.Message}", exception);
        }

        if (message.Headers.Count == 0 && message.Body is null)
        {
            throw new PermanentPortException("The file is not an email message: it has neither headers nor a body.");
        }

        return Convert(message);
    }

    // The parts of a body in order, the parts of a multipart within it included, but not those of an attached message,
    // which is read as a message of its own.
    private static IEnumerable<MimeEntity> Parts(MimeEntity? entity)
    {
        switch (entity)
        {
            case Multipart multipart:
                foreach (var part in multipart.SelectMany(Parts))
                {
                    yield return part;
                }

                break;
            case null:
                break;
            default:
                yield return entity;
                break;
        }
    }

    private static string? Addresses(InternetAddressList list) => list.Count == 0 ? null : string.Join(", ", list.Select(address => address.ToString()));

    private static string Name(MimeEntity entity, int index, string extension) =>
        entity.ContentDisposition?.FileName ?? entity.ContentType.Name ?? $"attachment-{index}.{extension}";
}
