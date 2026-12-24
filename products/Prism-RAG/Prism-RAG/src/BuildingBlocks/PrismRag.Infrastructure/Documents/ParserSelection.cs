using System.Collections.Frozen;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Infrastructure.Documents;

/// <summary>A parser as the catalogue lists it: what it is, whether it can be used now, and why not.</summary>
/// <param name="Descriptor">What the parser is.</param>
/// <param name="IsAvailable">False while the parser cannot run, for example while the parser host is down or its service is not configured.</param>
/// <param name="Reason">Why it cannot, when it cannot.</param>
public sealed record ParserCatalogEntry(ParserDescriptor Descriptor, bool IsAvailable, string? Reason = null);

/// <summary>
/// The parsers the plugins registered, by id, in the order they were registered, with whether each can run now. It
/// answers <c>GET /catalog/parsers</c>, so that the interface offers only parsers that can be used (FR-PARSE-014).
/// </summary>
public sealed class ParserRegistry
{
    private readonly IReadOnlyList<IDocumentParser> _parsers;
    private readonly FrozenDictionary<string, IDocumentParser> _byId;
    private readonly Func<string, bool> _isAvailable;

    /// <summary>Creates the registry.</summary>
    /// <param name="parsers">The parsers.</param>
    /// <param name="isAvailable">Whether a parser, by id, can run now; every parser can when null.</param>
    /// <exception cref="ArgumentException">Two parsers share an id.</exception>
    public ParserRegistry(IEnumerable<IDocumentParser> parsers, Func<string, bool>? isAvailable = null)
    {
        ArgumentNullException.ThrowIfNull(parsers);
        _parsers = [.. parsers];
        if (_parsers.GroupBy(parser => parser.Descriptor.Id, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1) is { } duplicate)
        {
            throw new ArgumentException($"Two parsers have the id '{duplicate.Key}'.", nameof(parsers));
        }

        _byId = _parsers.ToFrozenDictionary(parser => parser.Descriptor.Id, StringComparer.Ordinal);
        _isAvailable = isAvailable ?? (_ => true);
    }

    /// <summary>The parsers, in the order they were registered.</summary>
    public IReadOnlyList<IDocumentParser> Parsers => _parsers;

    /// <summary>The parser with the id, or null.</summary>
    public IDocumentParser? Find(string id) => _byId.GetValueOrDefault(id);

    /// <summary>True when the parser can run now: the host says so, and so does the parser when it can tell.</summary>
    public bool IsAvailable(string id) => _byId.TryGetValue(id, out var parser) && _isAvailable(id) && (parser as IParserAvailability)?.Availability.IsAvailable != false;

    /// <summary>The catalogue: every parser with its availability and, when it cannot be used, why.</summary>
    public IReadOnlyList<ParserCatalogEntry> Catalog() =>
        [.. _parsers.Select(parser => (parser as IParserAvailability)?.Availability is { IsAvailable: false } own
            ? new ParserCatalogEntry(parser.Descriptor, false, own.Reason)
            : new ParserCatalogEntry(parser.Descriptor, _isAvailable(parser.Descriptor.Id), _isAvailable(parser.Descriptor.Id) ? null : "It cannot run on this deployment now."))];
}

/// <summary>What the parser stage knows when it picks a parser for a file.</summary>
/// <param name="OverrideParserId">The parser the document override or the dataset's parser configuration names for the format, or null.</param>
/// <param name="TemplateParserIds">The parsers the dataset's template prefers, by format.</param>
public sealed record ParserChoice(string? OverrideParserId = null, IReadOnlyDictionary<string, string>? TemplateParserIds = null);

/// <summary>
/// Picks the parser of a file (design document 05, section 5.1), by the first rule that gives one that is registered,
/// available and able to read the file: the explicit parser of the document or the dataset; the template's preferred
/// parser for the format; the first registered parser of the format, the format being the one the content was
/// sniffed as.
/// </summary>
/// <param name="registry">The parsers.</param>
public sealed class ParserSelector(ParserRegistry registry)
{
    /// <summary>The parser for the file, or null when none can read it.</summary>
    public IDocumentParser? Select(SourceFileInfo file, ParserOptions options, ParserChoice? choice = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(options);
        choice ??= new ParserChoice();

        bool Usable(IDocumentParser? parser) => parser is not null && registry.IsAvailable(parser.Descriptor.Id) && parser.CanParse(file, options);

        if (choice.OverrideParserId is { } chosen && registry.Find(chosen) is var explicitParser && Usable(explicitParser))
        {
            return explicitParser;
        }

        if (choice.TemplateParserIds is { } preferred && preferred.TryGetValue(file.Extension, out var preferredId) && registry.Find(preferredId) is var templateParser && Usable(templateParser))
        {
            return templateParser;
        }

        return registry.Parsers.FirstOrDefault(parser => parser.Descriptor.Formats.Contains(file.Extension, StringComparer.OrdinalIgnoreCase) && Usable(parser));
    }
}
