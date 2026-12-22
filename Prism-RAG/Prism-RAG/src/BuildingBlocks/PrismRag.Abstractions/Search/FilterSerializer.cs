using System.Text.Json;
using PrismRag.Abstractions.Common;

namespace PrismRag.Abstractions.Search;

/// <summary>
/// Writes a <see cref="Filter"/> as JSON and reads it back. Each node carries an <c>op</c> property that
/// says which kind it is, for example <c>{"op":"eq","field":"lang","value":"en"}</c>.
/// </summary>
public static class FilterSerializer
{
    /// <summary>The filter as JSON text.</summary>
    public static string Serialize(Filter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return JsonSerializer.Serialize(filter, AbstractionsJsonContext.Default.Filter);
    }

    /// <summary>Reads a filter from JSON text.</summary>
    /// <exception cref="JsonException">The text is not a filter. The message says why.</exception>
    public static Filter Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        try
        {
            return JsonSerializer.Deserialize(json, AbstractionsJsonContext.Default.Filter)
                ?? throw new JsonException("The filter is empty.");
        }
        catch (NotSupportedException exception)
        {
            throw new JsonException("The filter holds a node without an 'op', or with one this host does not know.", exception);
        }
        catch (ArgumentException exception)
        {
            throw new JsonException($"The filter could not be read: {exception.Message}", exception);
        }
    }
}
