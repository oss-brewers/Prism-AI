using System.Text.Json.Serialization;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;

namespace PrismRag.Abstractions.Common;

/// <summary>
/// The generated JSON metadata of the contracts that have a JSON form of their own. It is generated at build
/// time because this assembly must stay usable from a trimmed, ahead-of-time compiled host.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ParsedDocument))]
[JsonSerializable(typeof(Filter))]
internal sealed partial class AbstractionsJsonContext : JsonSerializerContext;
