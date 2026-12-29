using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PrismRag.Migration.Export;

/// <summary>
/// Reads an export of a deployment of the reference implementation through the mapping of MAPPING.md: its
/// <c>manifest.json</c>, one text file per table under <c>tables/</c>, and its object storage under <c>objects/</c>, a
/// folder per bucket. Rows the source marks deleted are left out. Columns that hold secrets (password hashes, access
/// tokens, API keys) are never read into the model; the reader only counts the values it skipped, so that the report
/// can say the export should leave them out.
/// </summary>
internal static class ExportReader
{
    /// <summary>The version of the mapping this reader implements (MAPPING.md, section 1).</summary>
    public const int MappingVersion = 1;

    /// <summary>The manifest's name in the export's folder.</summary>
    public const string ManifestFile = "manifest.json";

    /// <summary>The value of the manifest's <c>format</c>.</summary>
    public const string ManifestFormat = "prism.rag.migration.export";

    /// <summary>The folder of the tables.</summary>
    public const string TablesFolder = "tables";

    /// <summary>The folder of the object storage, a folder per bucket.</summary>
    public const string ObjectsFolder = "objects";

    /// <summary>The extension of a table's file.</summary>
    public const string TableExtension = ".tsv";

    /// <summary>What a credential in a graph's tool settings is replaced by.</summary>
    public const string SecretMark = "(not read)";

    private static readonly HashSet<string> _secretSettings = new(StringComparer.OrdinalIgnoreCase) { "api_key", "apikey", "password", "smtp_password", "secret", "access_token", "token", "app_secret", "client_secret" };

    private static readonly string[] _required = ["user", "tenant", "user_tenant", "knowledgebase", "document"];

    private static readonly Dictionary<string, string[]> _requiredColumns = new(StringComparer.Ordinal)
    {
        ["user"] = ["id", "email"],
        ["tenant"] = ["id"],
        ["user_tenant"] = ["user_id", "tenant_id", "role"],
        ["tenant_llm"] = ["tenant_id", "llm_factory", "llm_name"],
        ["knowledgebase"] = ["id", "tenant_id", "name"],
        ["document"] = ["id", "kb_id", "name"],
        ["file"] = ["id", "parent_id"],
        ["file2document"] = ["file_id", "document_id"],
        ["dialog"] = ["id", "tenant_id", "name"],
        ["user_canvas"] = ["id", "user_id", "dsl"],
    };

    private static readonly Dictionary<string, string[]> _secretColumns = new(StringComparer.Ordinal)
    {
        ["user"] = ["password", "access_token"],
        ["tenant_llm"] = ["api_key"],
        ["tenant"] = ["public_key"],
    };

    /// <summary>Reads the export in a folder.</summary>
    /// <param name="directory">The export's folder.</param>
    /// <returns>What the export holds.</returns>
    /// <exception cref="ExportFormatException">The folder is not an export this version can read.</exception>
    public static SourceExport Read(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var root = Path.GetFullPath(directory);
        if (!Directory.Exists(root))
        {
            throw new ExportFormatException($"There is no export at {root}.");
        }

        var manifest = ReadManifest(root);
        var notes = new List<ExportNote>();
        var tables = new Dictionary<string, TabularFile>(StringComparer.Ordinal);
        foreach (var name in _requiredColumns.Keys)
        {
            var path = Path.Combine(root, TablesFolder, name + TableExtension);
            if (!File.Exists(path))
            {
                if (_required.Contains(name, StringComparer.Ordinal))
                {
                    throw new ExportFormatException($"The export has no {TablesFolder}/{name}{TableExtension}; MAPPING.md, section 3, lists the tables it needs.");
                }

                notes.Add(new ExportNote(name, $"The export has no {TablesFolder}/{name}{TableExtension}; nothing of it is imported."));
                continue;
            }

            var table = TabularFile.Parse(name, File.ReadAllText(path, Encoding.UTF8));
            var missing = _requiredColumns[name].Where(column => !table.Has(column)).ToList();
            if (missing.Count > 0)
            {
                throw new ExportFormatException($"The table {name} has no column {string.Join(", ", missing)}; MAPPING.md, section 3, lists the columns it needs.");
            }

            foreach (var secret in _secretColumns.GetValueOrDefault(name, []))
            {
                var held = table.Has(secret) ? table.Rows.Count(row => !string.IsNullOrEmpty(table.Value(row, secret))) : 0;
                if (held > 0)
                {
                    notes.Add(new ExportNote(name, string.Create(CultureInfo.InvariantCulture, $"The column {secret} holds {held} secret values, which were not read. Leave the column out of the export (MAPPING.md, section 3).")));
                }
            }

            tables[name] = table;
        }

        var users = Live(tables["user"], notes).Select(row => User(tables["user"], row)).ToList();
        var tenants = Live(tables["tenant"], notes).Select(row => Tenant(tables["tenant"], row)).ToList();
        var memberships = Live(tables["user_tenant"], notes).Select(row => Membership(tables["user_tenant"], row)).ToList();
        var models = tables.TryGetValue("tenant_llm", out var llm) ? Live(llm, notes).Select(row => Model(llm, row)).ToList() : [];
        var datasets = Live(tables["knowledgebase"], notes).Select(row => Dataset(tables["knowledgebase"], row, notes)).ToList();
        var documents = Documents(root, tables, notes);
        var assistants = tables.TryGetValue("dialog", out var dialog) ? Live(dialog, notes).Select(row => Assistant(dialog, row, notes)).ToList() : [];
        var agents = tables.TryGetValue("user_canvas", out var canvas) ? Live(canvas, notes).Select(row => Agent(canvas, row, notes)).ToList() : [];
        return new SourceExport(root, manifest, users, tenants, memberships, models, datasets, documents, assistants, agents, notes);
    }

    private static ExportManifest ReadManifest(string root)
    {
        var path = Path.Combine(root, ManifestFile);
        if (!File.Exists(path))
        {
            throw new ExportFormatException($"The export has no {ManifestFile}; MAPPING.md, section 2, shows what it holds.");
        }

        JsonObject manifest;
        try
        {
            manifest = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) as JsonObject ?? throw new ExportFormatException($"{ManifestFile} is not a JSON object.");
        }
        catch (JsonException failure)
        {
            throw new ExportFormatException($"{ManifestFile} is not JSON: {failure.Message}", failure);
        }

        if (Text(manifest["format"]) != ManifestFormat)
        {
            throw new ExportFormatException($"{ManifestFile} must say \"format\": \"{ManifestFormat}\".");
        }

        var version = manifest["mappingVersion"] is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;
        if (version != MappingVersion)
        {
            throw new ExportFormatException(string.Create(CultureInfo.InvariantCulture, $"The export was made for mapping version {version}; this tool reads version {MappingVersion} (MAPPING.md, section 1)."));
        }

        return new ExportManifest(version, Text(manifest["sourceSchema"]), Text(manifest["exportedAt"]));
    }

    // The source marks a deleted row with status 0 and keeps it.
    private static IEnumerable<string?[]> Live(TabularFile table, List<ExportNote> notes)
    {
        var deleted = 0;
        foreach (var row in table.Rows)
        {
            if (table.Value(row, "status") == "0")
            {
                deleted++;
                continue;
            }

            yield return row;
        }

        if (deleted > 0)
        {
            notes.Add(new ExportNote(table.Name, string.Create(CultureInfo.InvariantCulture, $"{deleted} rows marked deleted were left out.")));
        }
    }

    private static SourceUser User(TabularFile table, string?[] row) => new(
        Required(table, row, "id"),
        Required(table, row, "email"),
        table.Value(row, "nickname") is { Length: > 0 } nickname ? nickname : Required(table, row, "email"),
        table.Value(row, "language"),
        table.Value(row, "is_active") != "0",
        Flag(table.Value(row, "is_superuser")));

    private static SourceTenant Tenant(TabularFile table, string?[] row) => new(
        Required(table, row, "id"),
        table.Value(row, "name") is { Length: > 0 } name ? name : Required(table, row, "id"),
        Defaults(table, row));

    private static SourceMembership Membership(TabularFile table, string?[] row) => new(
        table.Value(row, "id") ?? $"{Required(table, row, "user_id")}:{Required(table, row, "tenant_id")}",
        Required(table, row, "user_id"),
        Required(table, row, "tenant_id"),
        Required(table, row, "role"),
        Defaults(table, row));

    private static SourceDefaults Defaults(TabularFile table, string?[] row) => new(
        Empty(table.Value(row, "llm_id")),
        Empty(table.Value(row, "embd_id")),
        Empty(table.Value(row, "rerank_id")),
        Empty(table.Value(row, "img2txt_id")),
        Empty(table.Value(row, "asr_id")),
        Empty(table.Value(row, "tts_id")));

    private static SourceModel Model(TabularFile table, string?[] row) => new(
        table.Value(row, "id") ?? $"{Required(table, row, "tenant_id")}:{Required(table, row, "llm_factory")}:{Required(table, row, "llm_name")}",
        Required(table, row, "tenant_id"),
        Required(table, row, "llm_factory"),
        Empty(table.Value(row, "model_type")),
        Required(table, row, "llm_name"),
        Empty(table.Value(row, "api_base")),
        Integer(table.Value(row, "max_tokens")) ?? 8192);

    private static SourceDataset Dataset(TabularFile table, string?[] row, List<ExportNote> notes) => new(
        Required(table, row, "id"),
        Required(table, row, "tenant_id"),
        Required(table, row, "name"),
        Empty(table.Value(row, "description")),
        Empty(table.Value(row, "language")),
        table.Value(row, "permission") ?? "me",
        Empty(table.Value(row, "embd_id")),
        table.Value(row, "parser_id") is { Length: > 0 } parser ? parser : "naive",
        Json(table, row, "parser_config", notes),
        Number(table.Value(row, "similarity_threshold")),
        Number(table.Value(row, "vector_similarity_weight")),
        Integer(table.Value(row, "pagerank")) ?? 0,
        table.Value(row, "created_by") ?? string.Empty);

    private static List<SourceDocument> Documents(string root, Dictionary<string, TabularFile> tables, List<ExportNote> notes)
    {
        // A document whose file went through the file manager is stored under the file's folder; any other under its dataset.
        var files = new Dictionary<string, (string Bucket, string Name)>(StringComparer.Ordinal);
        if (tables.TryGetValue("file", out var file))
        {
            foreach (var row in file.Rows)
            {
                var source = file.Value(row, "source_type");
                if (string.IsNullOrEmpty(source) || source == "local")
                {
                    if (file.Value(row, "location") is { Length: > 0 } location)
                    {
                        files[Required(file, row, "id")] = (Required(file, row, "parent_id"), location);
                    }
                }
            }
        }

        var byDocument = new Dictionary<string, (string Bucket, string Name)>(StringComparer.Ordinal);
        if (tables.TryGetValue("file2document", out var links))
        {
            foreach (var row in links.Rows)
            {
                if (links.Value(row, "document_id") is { } document && links.Value(row, "file_id") is { } fileId && files.TryGetValue(fileId, out var stored))
                {
                    byDocument.TryAdd(document, stored);
                }
            }
        }

        var table = tables["document"];
        var documents = new List<SourceDocument>();
        foreach (var row in Live(table, notes))
        {
            var id = Required(table, row, "id");
            var dataset = Required(table, row, "kb_id");
            var name = Required(table, row, "name");
            var (bucket, objectName) = byDocument.TryGetValue(id, out var stored) ? stored : (dataset, table.Value(row, "location") ?? name);
            var path = $"{ObjectsFolder}/{bucket}/{objectName}";
            if (!Inside(root, path))
            {
                notes.Add(new ExportNote("document", $"The document {id} names an object outside the export ({bucket}/{objectName}); it is not imported."));
                continue;
            }

            documents.Add(new SourceDocument(id, dataset, name, table.Value(row, "parser_id") ?? string.Empty, Integer64(table.Value(row, "size")) ?? 0, bucket, objectName, path));
        }

        return documents;
    }

    private static SourceAssistant Assistant(TabularFile table, string?[] row, List<ExportNote> notes)
    {
        var datasets = table.Value(row, "kb_ids") is { Length: > 0 } ids ? Strings(ids, table.Name, notes) : [];
        return new SourceAssistant(
            Required(table, row, "id"),
            Required(table, row, "tenant_id"),
            Required(table, row, "name"),
            Empty(table.Value(row, "description")),
            Empty(table.Value(row, "language")),
            Empty(table.Value(row, "llm_id")),
            Json(table, row, "llm_setting", notes),
            Json(table, row, "prompt_config", notes),
            Number(table.Value(row, "similarity_threshold")),
            Number(table.Value(row, "vector_similarity_weight")),
            Integer(table.Value(row, "top_n")),
            Integer(table.Value(row, "top_k")),
            Empty(table.Value(row, "rerank_id")),
            datasets,
            table.Value(row, "meta_data_filter") is { Length: > 0 } filter && filter is not "{}" and not "null");
    }

    private static SourceAgent Agent(TabularFile table, string?[] row, List<ExportNote> notes)
    {
        var owner = Required(table, row, "user_id");
        var definition = Json(table, row, "dsl", notes);
        var removed = RemoveSecrets(definition);
        if (removed > 0)
        {
            notes.Add(new ExportNote(table.Name, string.Create(CultureInfo.InvariantCulture, $"The graph {table.Value(row, "id")} holds {removed} credentials of its tools, which were not read.")));
        }

        var tags = (table.Value(row, "tags") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new SourceAgent(
            Required(table, row, "id"),
            owner,
            table.Value(row, "tenant_id") is { Length: > 0 } tenant ? tenant : owner,
            table.Value(row, "title") is { Length: > 0 } title ? title : Required(table, row, "id"),
            Empty(table.Value(row, "description")),
            table.Value(row, "permission") ?? "me",
            table.Value(row, "canvas_category") is { Length: > 0 } category ? category : "agent_canvas",
            tags,
            definition);
    }

    // A graph keeps its tools' credentials in their settings: each is replaced by a mark, so that the converter can still
    // say a credential is needed, and none is held in memory.
    private static int RemoveSecrets(JsonNode? node)
    {
        var removed = 0;
        switch (node)
        {
            case JsonObject json:
                foreach (var name in json.Select(pair => pair.Key).ToList())
                {
                    if (_secretSettings.Contains(name) && json[name] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0)
                    {
                        json[name] = SecretMark;
                        removed++;
                    }
                    else
                    {
                        removed += RemoveSecrets(json[name]);
                    }
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    removed += RemoveSecrets(item);
                }

                break;
        }

        return removed;
    }

    // A path the export names must stay inside its folder: an object name with ".." would otherwise read any file.
    private static bool Inside(string root, string relative)
    {
        if (relative.Split('/').Any(segment => segment is ".." or "." || segment.Length == 0) || Path.IsPathRooted(relative))
        {
            return false;
        }

        var objects = Path.GetFullPath(Path.Combine(root, ObjectsFolder)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(Path.Combine(root, relative)).StartsWith(objects, StringComparison.Ordinal);
    }

    private static string Required(TabularFile table, string?[] row, string column) =>
        table.Value(row, column) ?? throw new ExportFormatException($"A row of the table {table.Name} has no {column}.");

    private static string? Empty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool Flag(string? value) => value is "1" or "true" or "True" or "TRUE";

    private static int? Integer(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number is >= int.MinValue and <= int.MaxValue ? (int)number : null;

    private static long? Integer64(string? value) => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static double? Number(string? value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static JsonObject Json(TabularFile table, string?[] row, string column, List<ExportNote> notes)
    {
        if (table.Value(row, column) is not { Length: > 0 } text)
        {
            return [];
        }

        try
        {
            return JsonNode.Parse(text) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            notes.Add(new ExportNote(table.Name, $"The {column} of {table.Value(row, "id")} is not JSON; it was read as empty."));
            return [];
        }
    }

    private static List<string> Strings(string text, string table, List<ExportNote> notes)
    {
        try
        {
            return JsonNode.Parse(text) is JsonArray array ? [.. array.Select(Text).OfType<string>()] : [];
        }
        catch (JsonException)
        {
            notes.Add(new ExportNote(table, $"A list of ids is not JSON ({text}); it was read as empty."));
            return [];
        }
    }
}
