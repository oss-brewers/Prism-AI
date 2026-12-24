using Npgsql;
using NpgsqlTypes;

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>
/// The parameters of one statement as it is built. Every value a caller gives goes in here and the statement names
/// it as <c>@pN</c>; no value is ever written into the text of a statement.
/// </summary>
internal sealed class SqlParameters
{
    private readonly List<NpgsqlParameter> _parameters = [];

    /// <summary>The parameters added so far.</summary>
    public IReadOnlyList<NpgsqlParameter> All => _parameters;

    /// <summary>Adds a value and returns its placeholder.</summary>
    public string Add(object? value, NpgsqlDbType? type = null)
    {
        var name = $"p{_parameters.Count}";
        var parameter = type is { } known
            ? new NpgsqlParameter(name, known) { Value = value ?? DBNull.Value }
            : new NpgsqlParameter(name, value ?? DBNull.Value);
        _parameters.Add(parameter);
        return "@" + name;
    }

    /// <summary>Adds a JSON document, given as its text.</summary>
    public string Json(string json) => Add(json, NpgsqlDbType.Jsonb);

    /// <summary>Adds a list of JSON documents, given as their texts.</summary>
    public string JsonArray(IReadOnlyList<string> values) => Add(values.ToArray(), NpgsqlDbType.Array | NpgsqlDbType.Jsonb);

    /// <summary>Adds a dotted field name as the path <c>#&gt;</c> reads.</summary>
    public string Path(string field) => Add(field.Split('.'), NpgsqlDbType.Array | NpgsqlDbType.Text);

    /// <summary>Adds text.</summary>
    public string Text(string value) => Add(value, NpgsqlDbType.Text);

    /// <summary>Copies the parameters onto a command.</summary>
    public void ApplyTo(NpgsqlCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        foreach (var parameter in _parameters)
        {
            command.Parameters.Add(parameter.Clone());
        }
    }
}
