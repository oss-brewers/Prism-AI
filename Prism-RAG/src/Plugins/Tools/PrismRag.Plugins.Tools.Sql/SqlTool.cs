using System.ComponentModel;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Npgsql;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Tools.Sql;

[assembly: PrismRagPlugin(typeof(SqlToolPlugin))]

namespace PrismRag.Plugins.Tools.Sql;

/// <summary>Read-only SQL against an external database (FR-AGT-022): the <c>execute_sql</c> tool and the test of a <c>database</c> credential.</summary>
public sealed class SqlToolPlugin() : PrismRagPluginBase(PluginId, "SQL tool", PortId.AgentTool)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "tools.sql";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddToolProvider<SqlToolProvider>();
        builder.Services.AddSingleton<IToolCredentialTester, DatabaseCredentialTester>();
    }
}

/// <summary>Tests a <c>database</c> credential: connects, and runs <c>SELECT 1</c> in a read-only transaction.</summary>
public sealed class DatabaseCredentialTester : IToolCredentialTester
{
    /// <inheritdoc />
    public string Kind => SqlToolProvider.CredentialKind;

    /// <inheritdoc />
    public async Task<ToolCredentialTestResult> TestAsync(string value, CancellationToken cancellationToken)
    {
        if (SqlCredential.Parse(value, out var problem) is not { } credential)
        {
            return new ToolCredentialTestResult(false, problem ?? "The credential is not a database connection.");
        }

        try
        {
            await SqlExecutor.RunAsync(credential, "SELECT 1", 1, TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            return new ToolCredentialTestResult(true, $"Connected to the {credential.Provider} database.");
        }
        catch (Exception failure) when (failure is DbException or InvalidOperationException or OperationCanceledException or TimeoutException or ArgumentException && !cancellationToken.IsCancellationRequested)
        {
            return new ToolCredentialTestResult(false, $"Could not connect: {SqlToolProvider.Redact(failure.Message, credential)}");
        }
    }
}

/// <summary>
/// The connection a <c>database</c> tool credential holds, as JSON: the driver (<c>postgresql</c> or <c>mysql</c>)
/// and its connection string.
/// </summary>
/// <param name="Provider">The driver.</param>
/// <param name="ConnectionString">The connection string.</param>
public sealed record SqlCredential(string Provider, string ConnectionString)
{
    /// <summary>The drivers.</summary>
    public static IReadOnlyList<string> Providers { get; } = ["postgresql", "mysql"];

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
    public DbConnection Connection() => Provider == "mysql" ? new MySqlConnection(ConnectionString) : new NpgsqlConnection(ConnectionString);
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
/// Runs read-only SQL against an external database (FR-AGT-022): one statement, which must be a query (<c>SELECT</c>,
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
        await connection.OpenAsync(limit.Token).ConfigureAwait(false);
        await using var transaction = credential.Provider == "mysql"
            ? await ((MySqlConnection)connection).BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, limit.Token).ConfigureAwait(false)
            : await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, limit.Token).ConfigureAwait(false);
        try
        {
            if (credential.Provider == "postgresql")
            {
                await using var readOnly = connection.CreateCommand();
                readOnly.Transaction = transaction;
                readOnly.CommandText = "SET TRANSACTION READ ONLY";
                await readOnly.ExecuteNonQueryAsync(limit.Token).ConfigureAwait(false);
            }

            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = statement;
            command.CommandTimeout = (int)Math.Ceiling(timeout.TotalSeconds);
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SingleResult, limit.Token).ConfigureAwait(false);
            var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
            var rows = new List<IReadOnlyDictionary<string, object?>>();
            var truncated = false;
            while (await reader.ReadAsync(limit.Token).ConfigureAwait(false))
            {
                if (rows.Count == maxRows)
                {
                    truncated = true;
                    break;
                }

                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (var index = 0; index < columns.Count; index++)
                {
                    row[columns[index]] = Value(await reader.IsDBNullAsync(index, limit.Token).ConfigureAwait(false) ? null : reader.GetValue(index));
                }

                rows.Add(row);
            }

            return new SqlResult(columns, rows, truncated);
        }
        finally
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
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

/// <summary>
/// The Execute SQL tool (FR-AGT-022): <c>execute_sql</c> runs a read-only query against the database of the tool
/// credential its settings name, and answers with the rows as JSON and as a Markdown table.
/// </summary>
public sealed class SqlToolProvider : IAgentToolProvider
{
    /// <summary>The tool's name.</summary>
    public const string Name = "execute_sql";

    /// <summary>The kind of credential it reads.</summary>
    public const string CredentialKind = "database";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() =>
    [
        new ToolDescriptor
        {
            Name = Name,
            Description = "Runs one read-only SQL query against the configured database and answers with its rows.",
            ParameterSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"query":{"type":"string","description":"One SELECT query."}},"required":["query"]}"""),
            SettingsSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"credential":{"type":"string","title":"Database credential","x-prismrag-credential":"database"},"maxRows":{"type":"integer","minimum":1,"maximum":1000,"default":100},"timeoutSeconds":{"type":"integer","minimum":1,"maximum":60,"default":15}}}"""),
            CredentialKinds = [CredentialKind],
        },
    ];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new(
        [
            AIFunctionFactory.Create(
                ([Description("One SELECT query.")] string query, CancellationToken token) => RunAsync(context, query, token),
                new AIFunctionFactoryOptions { Name = Name, Description = "Runs one read-only SQL query against the configured database and answers with its rows." }),
        ]);
    }

    /// <summary>A call: the rows as JSON with a Markdown table, or why the query did not run, without the connection string.</summary>
    public static async Task<string> RunAsync(ToolActivationContext context, string query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var value = await context.GetCredentialAsync(CredentialKind, cancellationToken).ConfigureAwait(false);
        if (value is null)
        {
            return "The query did not run: no database credential is set for this tool.";
        }

        if (SqlCredential.Parse(value, out var problem) is not { } credential)
        {
            return $"The query did not run: {problem}";
        }

        var settings = context.Settings;
        var maxRows = Integer(settings, "maxRows") ?? 100;
        var timeout = TimeSpan.FromSeconds(Integer(settings, "timeoutSeconds") ?? 15);
        try
        {
            var result = await SqlExecutor.RunAsync(credential, query, maxRows, timeout, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Serialize(new { columns = result.Columns, rows = result.Rows, rowCount = result.Rows.Count, truncated = result.Truncated, markdown = result.Markdown() }, _json);
        }
        catch (Exception failure) when (failure is DbException or InvalidOperationException or OperationCanceledException or TimeoutException or ArgumentException && !cancellationToken.IsCancellationRequested)
        {
            return $"The query did not run: {Redact(failure.Message, credential)}";
        }
    }

    // A message of the driver without the connection string or its password, which some drivers repeat.
    internal static string Redact(string message, SqlCredential credential)
    {
        var redacted = message.Replace(credential.ConnectionString, "[connection]", StringComparison.Ordinal);
        foreach (var part in credential.ConnectionString.Split(';').Select(pair => pair.Split('=', 2)).Where(pair => pair.Length == 2 && pair[0].Trim().Contains("password", StringComparison.OrdinalIgnoreCase) && pair[1].Length > 0))
        {
            redacted = redacted.Replace(part[1], "[hidden]", StringComparison.Ordinal);
        }

        return redacted;
    }

    private static int? Integer(JsonElement? settings, string name) =>
        settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : null;
}
