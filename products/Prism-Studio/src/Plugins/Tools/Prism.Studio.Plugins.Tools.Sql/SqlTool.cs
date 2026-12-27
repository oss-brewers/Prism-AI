using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Npgsql;
using Prism.Studio.Extensions;
using Prism.Studio.Plans;

namespace Prism.Studio.Plugins.Tools.Sql;

/// <summary>The SQL tool (moved from Prism-RAG by its C3.3; re-seated by T7.5): <c>execute_sql</c>, a tool source.</summary>
public sealed class SqlToolPlugin : IStudioPlugin
{
    /// <inheritdoc />
    public string Id => "tools.sql";

    /// <inheritdoc />
    public void Register(StudioPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddToolSource<ExecuteSqlToolSource>();
    }
}

/// <summary>
/// The connection a <c>database</c> tool credential holds, as JSON: the driver (<c>postgresql</c>)
/// and its connection string.
/// </summary>
/// <param name="Provider">The driver.</param>
/// <param name="ConnectionString">The connection string.</param>
public sealed record SqlCredential(string Provider, string ConnectionString)
{
    /// <summary>The drivers.</summary>
    public static IReadOnlyList<string> Providers { get; } = ["postgresql"];

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>A credential's value, or why it is not one.</summary>
    public static SqlCredential? Parse(string? value, out string? problem)
    {
        problem = null;
        try
        {
            var credential = value is { Length: > 0 } ? JsonSerializer.Deserialize<SqlCredential>(value, _json) : null;
            var provider = Providers.FirstOrDefault(known => string.Equals(known, credential?.Provider?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (credential is null || provider is null || string.IsNullOrWhiteSpace(credential.ConnectionString))
            {
                problem = $"A database credential is {{ \"provider\": one of {string.Join(", ", Providers)}, \"connectionString\": \"…\" }}.";
                return null;
            }

            return credential with { Provider = provider };
        }
        catch (JsonException)
        {
            problem = "The database credential is not JSON.";
            return null;
        }
    }

    /// <summary>A connection of the driver, not opened.</summary>
    public DbConnection Connection() => new NpgsqlConnection(ConnectionString);
}

/// <summary>What a statement returned: its columns, its rows (at most the cap), whether there were more, and the rows as Markdown.</summary>
/// <param name="Columns">The columns.</param>
/// <param name="Rows">The rows, each column by name.</param>
/// <param name="Truncated">True when the statement returned more rows than the cap.</param>
public sealed record SqlResult(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows, bool Truncated)
{
    /// <summary>The rows as a Markdown table.</summary>
    public string Markdown()
    {
        var builder = new StringBuilder();
        builder.Append("| ").AppendJoin(" | ", Columns.Select(Cell)).AppendLine(" |");
        builder.Append('|').AppendJoin('|', Columns.Select(_ => "---")).AppendLine("|");
        foreach (var row in Rows)
        {
            builder.Append("| ").AppendJoin(" | ", Columns.Select(column => Cell(Convert.ToString(row[column], CultureInfo.InvariantCulture) ?? string.Empty))).AppendLine(" |");
        }

        if (Truncated)
        {
            builder.AppendLine().Append(CultureInfo.InvariantCulture, $"Only the first {Rows.Count} rows are shown.");
        }

        return builder.ToString();
    }

    private static string Cell(string value) => value.Replace("|", "\\|", StringComparison.Ordinal).ReplaceLineEndings(" ");
}

/// <summary>
/// Runs read-only SQL against an external database : one statement, which must be a query (<c>SELECT</c>,
/// or <c>WITH</c> … <c>SELECT</c>), inside a read-only transaction where the database has one, which is rolled back in
/// any case; with a statement timeout and a row cap. The connection string comes from a tool credential of kind
/// <c>database</c> and never appears in what a call returns.
/// </summary>
public static partial class SqlExecutor
{
    /// <summary>The most rows a call returns.</summary>
    public const int MaximumRows = 1000;

    /// <summary>The longest a statement may run.</summary>
    public static readonly TimeSpan MaximumTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Why a statement may not run, or null when it may: one query, nothing that writes.</summary>
    public static string? Problem(string? statement)
    {
        var text = Strip(statement ?? string.Empty).Trim().TrimEnd(';').Trim();
        if (text.Length == 0)
        {
            return "Give a SQL query.";
        }

        if (text.Contains(';', StringComparison.Ordinal))
        {
            return "Give one statement.";
        }

        if (!Query().IsMatch(text))
        {
            return "Only a query (SELECT, or WITH … SELECT) may run.";
        }

        return Writes().IsMatch(text) ? "The query may not change data or the database." : null;
    }

    /// <summary>Runs a query, as the tool and the connection test do.</summary>
    public static async Task<SqlResult> RunAsync(SqlCredential credential, string statement, int maxRows, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credential);
        if (Problem(statement) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }

        maxRows = Math.Clamp(maxRows, 1, MaximumRows);
        timeout = timeout <= TimeSpan.Zero || timeout > MaximumTimeout ? MaximumTimeout : timeout;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout + TimeSpan.FromSeconds(2));
        await using var connection = credential.Connection();
        await connection.OpenAsync(limit.Token);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, limit.Token);
        try
        {
            await using (var readOnly = connection.CreateCommand())
            {
                readOnly.Transaction = transaction;
                readOnly.CommandText = "SET TRANSACTION READ ONLY";
                await readOnly.ExecuteNonQueryAsync(limit.Token);
            }

            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = statement;
            command.CommandTimeout = (int)Math.Ceiling(timeout.TotalSeconds);
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleResult, limit.Token);
            var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
            var rows = new List<IReadOnlyDictionary<string, object?>>();
            var truncated = false;
            while (await reader.ReadAsync(limit.Token))
            {
                if (rows.Count == maxRows)
                {
                    truncated = true;
                    break;
                }

                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (var index = 0; index < columns.Count; index++)
                {
                    row[columns[index]] = Value(await reader.IsDBNullAsync(index, limit.Token) ? null : reader.GetValue(index));
                }

                rows.Add(row);
            }

            return new SqlResult(columns, rows, truncated);
        }
        finally
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
    }

    // A value as JSON writes it: numbers, text, booleans and times as they are; anything else as its text.
    private static object? Value(object? value) => value switch
    {
        null => null,
        string or bool or int or long or short or byte or decimal or double or float or DateTime or DateTimeOffset or Guid => value,
        byte[] bytes => Convert.ToBase64String(bytes),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    // The statement without its comments and quoted text, so that neither hides a word the checks look for.
    private static string Strip(string statement) => Quoted().Replace(Comments().Replace(statement, " "), "''");

    [GeneratedRegex(@"--[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comments();

    [GeneratedRegex(@"'(?:[^']|'')*'|""(?:[^""])*""|`[^`]*`|\[[^\]]*\]")]
    private static partial Regex Quoted();

    // SQL keywords and identifiers are ASCII: a keyword is bounded by anything that is not a letter, digit or underscore.
    [GeneratedRegex(@"^\s*(select|with)(?![A-Za-z0-9_])", RegexOptions.IgnoreCase)]
    private static partial Regex Query();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])(insert|update|delete|merge|upsert|replace|create|alter|drop|truncate|grant|revoke|exec|execute|call|copy|into|lock|vacuum|analyze|set|use|declare|begin|commit|rollback|attach|detach|load|handler|pg_sleep|xp_[A-Za-z0-9_]+|sp_[A-Za-z0-9_]+)(?![A-Za-z0-9_])", RegexOptions.IgnoreCase)]
    private static partial Regex Writes();
}

/// <summary><c>execute_sql</c>: runs one read-only query against the PostgreSQL database the tool's credential holds (its value is
/// <c>{ "provider": "postgresql", "connectionString": "…" }</c>, read at the call), with the settings' row cap (<c>maxRows</c>) and time limit
/// (<c>timeoutSeconds</c>); it answers with the columns, the rows and a Markdown table, and never with the connection string.</summary>
public sealed class ExecuteSqlToolSource : IToolSource
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public string Kind => "execute_sql";

    /// <inheritdoc />
    public JsonElement SettingsSchema { get; } = JsonElement.Parse("""
        { "type": "object", "properties": {
            "maxRows": { "type": "integer", "minimum": 1, "maximum": 1000 }, "timeoutSeconds": { "type": "integer", "minimum": 1, "maximum": 60 } } }
        """);

    /// <summary>Runs a query for a tool, or says why it did not.</summary>
    public static async Task<string> RunAsync(ToolPlan tool, ToolActivation activation, string query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(activation);
        var value = tool.Credential is { Length: > 0 } name && activation.ReadCredential is { } read ? await read(name, ct) : null;
        if (value is null)
        {
            return "The query did not run: no database credential is set for this tool.";
        }

        if (SqlCredential.Parse(value, out var problem) is not { } credential)
        {
            return $"The query did not run: {problem}";
        }

        var maxRows = Integer(tool.Source.Settings, "maxRows") ?? 100;
        var timeout = TimeSpan.FromSeconds(Integer(tool.Source.Settings, "timeoutSeconds") ?? 15);
        try
        {
            var result = await SqlExecutor.RunAsync(credential, query, maxRows, timeout, ct);
            return JsonSerializer.Serialize(new { columns = result.Columns, rows = result.Rows, rowCount = result.Rows.Count, truncated = result.Truncated, markdown = result.Markdown() }, Json);
        }
        catch (Exception failure) when (failure is DbException or InvalidOperationException or OperationCanceledException or TimeoutException or ArgumentException && !ct.IsCancellationRequested)
        {
            return $"The query did not run: {Redact(failure.Message, credential)}";
        }
    }

    /// <summary>A driver's message without the connection string or its password.</summary>
    public static string Redact(string message, SqlCredential credential)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(credential);
        var redacted = message.Replace(credential.ConnectionString, "[connection]", StringComparison.Ordinal);
        foreach (var part in credential.ConnectionString.Split(';').Select(pair => pair.Split('=', 2)).Where(pair => pair.Length == 2 && pair[0].Trim().Contains("password", StringComparison.OrdinalIgnoreCase) && pair[1].Length > 0))
        {
            redacted = redacted.Replace(part[1], "[hidden]", StringComparison.Ordinal);
        }

        return redacted;
    }

    /// <inheritdoc />
    public ValueTask<AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return ValueTask.FromResult(AIFunctionFactory.Create((string query, CancellationToken token) => RunAsync(tool, activation, query, token), tool.Descriptor.Name, tool.Descriptor.Description));
    }

    /// <inheritdoc />
    public async ValueTask<ToolTestResult> TestAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct)
    {
        var answer = await RunAsync(tool, activation, "SELECT 1 AS ok", ct);
        return new ToolTestResult(!answer.StartsWith("The query did not run", StringComparison.Ordinal), answer.Length <= 2000 ? answer : answer[..2000]);
    }

    private static int? Integer(JsonElement settings, string name) =>
        settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : null;
}
