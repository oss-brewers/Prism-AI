using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Operations;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Security.Tests;

/// <summary>
/// Puts a resource of a tenant-owned kind into a tenant, for the isolation suite to look for from another one. Each
/// tenant-owned entity of the product has one, which <see cref="IsolationSuite.Unseeded"/> checks.
/// </summary>
internal interface IIsolationSeeder
{
    /// <summary>The tenant-owned entity the seeder makes.</summary>
    Type EntityType { get; }

    /// <summary>Makes one in the tenant, as its owner.</summary>
    Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace);
}

/// <summary>
/// What a seeder made: a text that must never appear in another tenant's answers, and the route values that name it, if
/// routes do.
/// </summary>
/// <param name="Secret">The text.</param>
/// <param name="RouteValue">The name of the route value, such as <c>operationId</c>.</param>
/// <param name="Id">Its value.</param>
/// <param name="More">Further route values that name it, such as a template's <c>kind</c> beside its <c>name</c>.</param>
internal sealed record IsolationSeed(string Secret, string? RouteValue = null, string? Id = null, IReadOnlyDictionary<string, string>? More = null);

/// <summary>Rows written as a table's owner, past row-level security, for what no route writes.</summary>
internal static class RowSeeds
{
    public static async Task ExecuteAsync(SecurityHost host, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new Npgsql.NpgsqlConnection(host.Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>The body of a success, which must be one.</summary>
    public static async Task<JsonElement> CreatedAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.Created)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(expected, $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}: {text}");
        return JsonElement.Parse(text).Clone();
    }
}

/// <summary>An operation of the tenant (Platform), reached at <c>/rag/v1/operations/{operationId}</c>.</summary>
internal sealed class OperationSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Platform.Domain.Operation, PrismRag.Platform", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var kind = $"seeded-{IdFactory.System.NewGuid():N}";
        Guid id;
        await using (var scope = host.App.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(workspace, owner.User, PrismRag.SharedKernel.WorkspaceRole.Owner))
        {
            id = await scope.ServiceProvider.GetRequiredService<IOperationTracker>().StartAsync(kind, resource: null, TestContext.Current.CancellationToken);
        }

        return new IsolationSeed(kind, "operationId", id.ToString());
    }
}

/// <summary>A setting of the tenant (Platform), under the suite's own setting of tenant scope.</summary>
internal sealed class WorkspaceSettingSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Platform.Domain.WorkspaceSetting, PrismRag.Platform", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var value = $"seeded-{IdFactory.System.NewGuid():N}";
        (await host.App.Services.GetRequiredService<ISettings>().SetAsync(SecurityHost.WorkspaceNote, value, workspace, TestContext.Current.CancellationToken)).IsSuccess.Should().BeTrue();
        return new IsolationSeed(value);
    }
}

/// <summary>
/// The knowledge module's seeders: datasets made through the route as the tenant's owner, pinned to templates (the
/// built-in general one unless told otherwise), with the deployment's default embedding model, a Prism Gateway connection.
/// </summary>
internal static class KnowledgeSeeds
{
    public static async Task<(string Id, string Name)> DatasetAsync(Caller owner, TenantId workspace, string sharingScope = "private", IReadOnlyList<string>? templates = null)
    {
        var name = $"seeded-{IdFactory.System.NewGuid():N}";
        using var created = await owner.SendAsync(HttpMethod.Post, "/rag/v1/datasets", new { name, sharingScope, templates = templates ?? ["builtin/general@1"] }, workspace);
        return ((await RowSeeds.CreatedAsync(created)).GetProperty("id").GetString()!, name);
    }
}

/// <summary>A dataset of the tenant (Knowledge), reached at <c>/rag/v1/datasets/{datasetId}</c>.</summary>
internal sealed class DatasetSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.Dataset, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        // Shared with its tenant, so that only the tenant boundary keeps it from another one.
        var (id, name) = await KnowledgeSeeds.DatasetAsync(owner, workspace, "workspace");
        return new IsolationSeed(name, "datasetId", id);
    }
}

/// <summary>A template pin of a dataset of the tenant (Knowledge, C4.4): the dataset is pinned to a template of the tenant's own, whose name is the secret.</summary>
internal sealed class DatasetTemplatePinSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.DatasetTemplatePin, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var template = TemplateSeeds.Name("pinned");
        await TemplateSeeds.PublishAsync(owner, workspace, template, description: "A template a dataset pins.", notes: null);
        await KnowledgeSeeds.DatasetAsync(owner, workspace, "workspace", [template]);
        return new IsolationSeed(template);
    }
}

/// <summary>The documents of the knowledge seeders: uploaded through the route, to a dataset shared with the tenant.</summary>
internal static class DocumentSeeds
{
    public static async Task<(string Dataset, string Document, string Name)> UploadAsync(Caller owner, TenantId workspace)
    {
        var (dataset, _) = await KnowledgeSeeds.DatasetAsync(owner, workspace, "workspace");
        var name = $"seeded-{IdFactory.System.NewGuid():N}.txt";
        using var body = new MultipartFormDataContent();
        body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes($"content {name}")), "files", name);
        using var uploaded = await owner.SendAsync(HttpMethod.Post, $"/rag/v1/datasets/{dataset}/documents", body, workspace);
        var document = (await RowSeeds.CreatedAsync(uploaded)).EnumerateArray().Single().GetProperty("id").GetString()!;
        return (dataset, document, name);
    }
}

/// <summary>A document of the tenant (Knowledge), reached at <c>/rag/v1/datasets/{datasetId}/documents/{documentId}</c>.</summary>
internal sealed class DocumentSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.Document, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var (_, document, name) = await DocumentSeeds.UploadAsync(owner, workspace);
        return new IsolationSeed(name, "documentId", document);
    }
}

/// <summary>The stored file of a document of the tenant (Knowledge); its hash is the secret.</summary>
internal sealed class BlobSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.Blob, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var (_, _, name) = await DocumentSeeds.UploadAsync(owner, workspace);
        return new IsolationSeed(ContentHash.OfString($"content {name}").ToHex());
    }
}

/// <summary>
/// A grant on a dataset of the tenant (Access, C3.4), reached at <c>/rag/v1/datasets/{datasetId}/grants/{grantId}</c>; the
/// grant's id is the secret, as nothing else of it is the tenant's own text.
/// </summary>
internal sealed class ResourceGrantSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Access.Domain.Grant, PrismRag.Access", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var (dataset, _) = await KnowledgeSeeds.DatasetAsync(owner, workspace, "workspace");
        using var granted = await owner.SendAsync(HttpMethod.Post, $"/rag/v1/datasets/{dataset}/grants", new { principalKind = "user", principalId = owner.User, role = "admin" }, workspace);
        var id = (await RowSeeds.CreatedAsync(granted, HttpStatusCode.OK)).GetProperty("id").GetString()!;
        return new IsolationSeed(id, "grantId", id);
    }
}

/// <summary>An upload session of the tenant (Knowledge), reached at <c>/rag/v1/datasets/{datasetId}/uploads/{uploadId}</c>; its file name is the secret.</summary>
internal sealed class UploadSessionSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Application.UploadSession, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var (dataset, _) = await KnowledgeSeeds.DatasetAsync(owner, workspace, "workspace");
        var name = $"seeded-upload-{IdFactory.System.NewGuid():N}.txt";
        using var body = System.Net.Http.Json.JsonContent.Create(new { fileName = name });
        using var created = await owner.SendAsync(HttpMethod.Post, $"/rag/v1/datasets/{dataset}/uploads", body, workspace);
        var session = (await RowSeeds.CreatedAsync(created)).GetProperty("id").GetString()!;
        return new IsolationSeed(name, "uploadId", session);
    }
}

/// <summary>A generation of a document of the tenant (Knowledge), which ingestion writes; written here as the table's owner.</summary>
internal sealed class DocumentGenerationSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.DocumentGeneration, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var (_, document, _) = await DocumentSeeds.UploadAsync(owner, workspace);
        var secret = $"generation-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO document_generations (id, tenant_id, document_id, generation, state, config_hash, content_hash, chunk_count, stage_results) "
            + "VALUES (@id, @workspace, @document, 1, 'building', @secret, @secret, 0, '{}'::jsonb)",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("document", DocumentId.Parse(document).Value), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>A row of a table document in the relational projection (Knowledge), which ingestion writes; written here as the table's owner, its value the secret.</summary>
internal sealed class DatasetRowSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.DatasetRowRecord, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var (dataset, document, _) = await DocumentSeeds.UploadAsync(owner, workspace);
        var secret = $"row-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO dataset_rows (id, tenant_id, dataset_id, document_id, generation, row_index, fields) VALUES (@id, @workspace, @dataset, @document, 1, 0, @fields::jsonb)",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("dataset", DatasetId.Parse(dataset).Value), ("document", DocumentId.Parse(document).Value),
            ("fields", JsonSerializer.Serialize(new Dictionary<string, string> { ["Name"] = secret })));
        return new IsolationSeed(secret);
    }
}

/// <summary>A folder of the tenant's file manager (Knowledge), reached at <c>/rag/v1/folders/{folderId}</c>.</summary>
internal sealed class FolderSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.Folder, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var name = $"folder-{IdFactory.System.NewGuid():N}";
        using var created = await owner.SendAsync(HttpMethod.Post, "/rag/v1/folders", new { name }, workspace);
        var id = (await RowSeeds.CreatedAsync(created)).GetProperty("id").GetString()!;
        return new IsolationSeed(name, "folderId", id);
    }
}

/// <summary>A file of the tenant's file manager (Knowledge), reached at <c>/rag/v1/files/{fileId}</c>.</summary>
internal sealed class StoredFileSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.StoredFile, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var name = $"file-{IdFactory.System.NewGuid():N}.txt";
        using var body = new MultipartFormDataContent();
        body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes($"content {name}")), "files", name);
        using var uploaded = await owner.SendAsync(HttpMethod.Post, "/rag/v1/files", body, workspace);
        var id = (await RowSeeds.CreatedAsync(uploaded)).EnumerateArray().Single().GetProperty("id").GetString()!;
        return new IsolationSeed(name, "fileId", id);
    }
}

/// <summary>A manual change to a chunk of a document of the tenant (Knowledge, FR-CHK-003…006).</summary>
internal sealed class ChunkOverrideSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.ChunkOverride, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var (dataset, document, _) = await DocumentSeeds.UploadAsync(owner, workspace);
        var secret = $"chunk-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO chunk_overrides (id, tenant_id, dataset_id, document_id, generation, chunk_id, kind, patch, created_at, updated_at) "
            + "VALUES (@id, @workspace, @dataset, @document, 1, 'c1', 'edit', @patch::jsonb, now(), now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("dataset", DatasetId.Parse(dataset).Value), ("document", DocumentId.Parse(document).Value),
            ("patch", JsonSerializer.Serialize(new Dictionary<string, string> { ["text"] = secret })));
        return new IsolationSeed(secret);
    }
}

/// <summary>An upload a content scanner flagged in the tenant (Knowledge, FR-FILE-008); its file name is the secret, written as the table's owner.</summary>
internal sealed class QuarantinedUploadSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.QuarantinedUpload, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var secret = $"quarantined-{IdFactory.System.NewGuid():N}.pdf";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO quarantined_uploads (id, tenant_id, file_name, media_type, sha256, size_bytes, threat, scanner, source, uploaded_by, storage_key, quarantined_at) "
            + "VALUES (@id, @workspace, @secret, 'application/pdf', repeat('a', 64), 1, 'Seeded.Threat', 'seeded', 'upload', @owner, 'ws/seeded/quarantine/seeded', now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("secret", secret), ("owner", owner.User));
        return new IsolationSeed(secret);
    }
}

/// <summary>
/// The names the suite gives a template and a skill of the tenant: the same name for both, so that the routes that name
/// either (<c>{kind}/{name}</c>, <c>{name}/versions/{version}</c>) are called with what was made in the other tenant.
/// </summary>
internal static class IsolationNames
{
    public static string Shared { get; } = TemplateSeeds.Name("isolated");
}

/// <summary>The templates module's seeders (C4.2): an ingestion template drafted and published through the routes.</summary>
internal static class TemplateSeeds
{
    /// <summary>A template's or a skill's name: lower case, words joined by hyphens, at most 64 characters.</summary>
    public static string Name(string stem) => $"{stem}-{IdFactory.System.NewGuid():N}"[..Math.Min(stem.Length + 13, 64)];

    /// <summary>Drafts and publishes an ingestion template that extends the built-in general one; its first version.</summary>
    public static async Task PublishAsync(Caller owner, TenantId workspace, string name, string description, string? notes)
    {
        var document = new { template = "prism.rag/1.0", kind = "ingestion", extends = "builtin/general@1", description };
        using var drafted = await owner.SendAsync(HttpMethod.Put, $"/rag/v1/templates/ingestion/{name}/draft", new { baseHash = (string?)null, document }, workspace);
        var draft = await RowSeeds.CreatedAsync(drafted, HttpStatusCode.OK);
        using var published = await owner.SendAsync(HttpMethod.Post, $"/rag/v1/templates/ingestion/{name}:publish", new { draftHash = draft.GetProperty("draftHash").GetString(), notes }, workspace);
        await RowSeeds.CreatedAsync(published, HttpStatusCode.OK);
    }
}

/// <summary>A template of the tenant (Templates), reached at <c>/rag/v1/templates/{kind}/{name}</c>; its description is the secret.</summary>
internal sealed class TemplateSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Templates.Domain.Template, PrismRag.Templates", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var secret = $"template-{IdFactory.System.NewGuid():N}";
        await TemplateSeeds.PublishAsync(owner, workspace, IsolationNames.Shared, secret, notes: null);
        return new IsolationSeed(secret, "name", IsolationNames.Shared, new Dictionary<string, string>(StringComparer.Ordinal) { ["kind"] = "ingestion", ["number"] = "1" });
    }
}

/// <summary>A published version of a template of the tenant (Templates); its notes are the secret.</summary>
internal sealed class TemplateVersionSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Templates.Domain.TemplateVersion, PrismRag.Templates", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var secret = $"template-notes-{IdFactory.System.NewGuid():N}";
        await TemplateSeeds.PublishAsync(owner, workspace, TemplateSeeds.Name("versioned"), "A template with notes.", secret);
        return new IsolationSeed(secret);
    }
}

/// <summary>The skill library's seeders (C4.6): a version of a skill put through the route from its files.</summary>
internal static class SkillSeeds
{
    /// <summary>Puts a version of a skill whose front matter has the description given, with its label and a resource file; the version.</summary>
    public static async Task<string> PutAsync(Caller owner, TenantId workspace, string name, string description, string label, string resource)
    {
        using var form = new MultipartFormDataContent();
        foreach (var (path, text) in new[] { ("SKILL.md", $"---\nname: {name}\ndescription: {description}\n---\nRead the document. See {resource}.\n"), (resource, "Terms.") })
        {
            var content = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/markdown");
            form.Add(content, "files", path);
        }

        form.Add(new StringContent(label), "label");
        using var put = await owner.SendAsync(HttpMethod.Put, $"/rag/v1/skills/{name}/versions", form, workspace);
        return (await RowSeeds.CreatedAsync(put, HttpStatusCode.OK)).GetProperty("version").GetString()!;
    }
}

/// <summary>A skill of the tenant (Templates), reached at <c>/rag/v1/skills/{name}/versions/{version}</c>; its description is the secret.</summary>
internal sealed class SkillSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Templates.Skills.SkillRecord, PrismRag.Templates", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var secret = $"Skill description {IdFactory.System.NewGuid():N}";
        var version = await SkillSeeds.PutAsync(owner, workspace, IsolationNames.Shared, secret, "first", "references/terms.md");
        return new IsolationSeed(secret, "version", version, new Dictionary<string, string>(StringComparer.Ordinal) { ["name"] = IsolationNames.Shared, ["path"] = "SKILL.md" });
    }
}

/// <summary>A version of a skill of the tenant (Templates); its label is the secret.</summary>
internal sealed class SkillVersionSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Templates.Skills.SkillVersionRecord, PrismRag.Templates", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var secret = $"label-{IdFactory.System.NewGuid():N}";
        await SkillSeeds.PutAsync(owner, workspace, TemplateSeeds.Name("labelled"), "A skill with a label.", secret, "references/terms.md");
        return new IsolationSeed(secret);
    }
}

/// <summary>A file of a version of a skill of the tenant (Templates); its path is the secret.</summary>
internal sealed class SkillFileSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Templates.Skills.SkillFileRecord, PrismRag.Templates", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var secret = $"resource-{IdFactory.System.NewGuid():N}";
        await SkillSeeds.PutAsync(owner, workspace, TemplateSeeds.Name("filed"), "A skill with a resource.", "first", $"references/{secret}.md");
        return new IsolationSeed(secret);
    }
}

/// <summary>The ingestion tables (WP-3.10), which the ingestion service and its worker write; seeded as the tables' owner.</summary>
internal static class IngestionSeeds
{
    public static async Task<Guid> RunAsync(SecurityHost host, TenantId workspace, string error)
    {
        var run = IdFactory.System.NewGuid();
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO ingestion_runs (id, tenant_id, document_id, dataset_id, trigger, pipeline_ref, config_hash, target_generation, status, progress, attempt, cancel_requested, error, counters, version, created_at) "
            + "VALUES (@run, @workspace, @document, @dataset, 'manual', 'builtin:general', 'hash', 1, 'failed', 0, 1, false, @error, '{}'::jsonb, 1, now())",
            ("run", run), ("workspace", workspace.Value), ("document", IdFactory.System.NewGuid()), ("dataset", IdFactory.System.NewGuid()), ("error", error));
        return run;
    }
}

/// <summary>An ingestion run of the tenant, reached at <c>/rag/v1/ingestion-runs/{runId}</c>; its error is the secret.</summary>
internal sealed class IngestionRunSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Ingestion.Domain.IngestionRun, PrismRag.Ingestion", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var secret = $"ingestion-run-{IdFactory.System.NewGuid():N}";
        var run = await IngestionSeeds.RunAsync(host, workspace, secret);
        return new IsolationSeed(secret, "runId", run.ToString());
    }
}

/// <summary>A stage of an ingestion run of the tenant; its error is the secret.</summary>
internal sealed class StageRunSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Ingestion.Domain.StageRun, PrismRag.Ingestion", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var run = await IngestionSeeds.RunAsync(host, workspace, "stage-owner");
        var secret = $"ingestion-stage-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO ingestion_stage_runs (run_id, position, tenant_id, stage, status, started_at, counters, warnings, error) VALUES (@run, 0, @workspace, 'parse', 'failed', now(), '{}'::jsonb, '[]'::jsonb, @secret)",
            ("run", run), ("workspace", workspace.Value), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>A message of an ingestion run of the tenant; its text is the secret.</summary>
internal sealed class IngestionMessageSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Ingestion.Infrastructure.IngestionMessage, PrismRag.Ingestion", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var run = await IngestionSeeds.RunAsync(host, workspace, "message-owner");
        var secret = $"ingestion-message-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO ingestion_messages (run_id, at, tenant_id, level, text) VALUES (@run, now(), @workspace, 'info', @secret)",
            ("run", run), ("workspace", workspace.Value), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>A vector of the embedding cache of the tenant; its model key is the secret.</summary>
internal sealed class EmbeddingCacheEntrySeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Ingestion.Indexing.EmbeddingCacheEntry, PrismRag.Ingestion", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var secret = $"embedding-cache-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO embedding_cache (tenant_id, model_key, text_hash, vector, created_at) VALUES (@workspace, @secret, 'hash', '\\x00000000'::bytea, now())",
            ("workspace", workspace.Value), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>An answer of the enrichment cache of the tenant; its value is the secret.</summary>
internal sealed class EnrichmentCacheEntrySeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Ingestion.Stages.EnrichmentCacheEntry, PrismRag.Ingestion", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var secret = $"enrichment-cache-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO enrichment_cache (tenant_id, key, value, created_at) VALUES (@workspace, @key, @secret, now())",
            ("workspace", workspace.Value), ("key", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret)))), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>A maintenance operation of the search store started in the tenant; its request names the secret.</summary>
internal sealed class SearchOperationSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Ingestion.Maintenance.SearchOperation, PrismRag.Ingestion", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var secret = $"search-operation-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO search_operations (id, tenant_id, kind, request, created_at) VALUES (@id, @workspace, 'search.verify', jsonb_build_object('target', @secret::text), now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>The compilation module's seeders: rows of its tables, written as the tables' owner.</summary>
internal static class CompilationSeeds
{
    /// <summary>Writes a row of a compilation table in the tenant, as the table's owner, and answers the secret it holds.</summary>
    public static async Task<string> RowAsync(SecurityHost host, TenantId workspace, string stem, string sql)
    {
        var secret = $"{stem}-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(host, sql, ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("other", IdFactory.System.NewGuid()), ("secret", secret));
        return secret;
    }
}

/// <summary>An artifact of a dataset of the tenant (Compilation); its title is the secret.</summary>
internal sealed class ArtifactSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Compilation.Domain.Artifact, PrismRag.Compilation", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace) =>
        new(await CompilationSeeds.RowAsync(host, workspace, "artifact",
            "INSERT INTO artifacts (id, tenant_id, dataset_id, kind, slug, title, body, sources, content_hash, is_manual, generation, updated_at) "
            + "VALUES (@id, @workspace, @other, 'wiki', 'page', @secret, '{}'::jsonb, '[]'::jsonb, 'hash', false, 1, now())"));
}

/// <summary>An edge between artifacts of the tenant (Compilation); its relation is the secret.</summary>
internal sealed class ArtifactEdgeSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Compilation.Domain.ArtifactEdge, PrismRag.Compilation", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace) =>
        new(await CompilationSeeds.RowAsync(host, workspace, "edge",
            "INSERT INTO artifact_edges (id, tenant_id, dataset_id, from_id, to_id, relation, weight, sources) "
            + "VALUES (@id, @workspace, @other, @other, @other, @secret, 1, '[]'::jsonb)"));
}

/// <summary>A change waiting to be compiled in the tenant (Compilation); the worker that claimed it is the secret.</summary>
internal sealed class CompileBacklogSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Compilation.Domain.CompileBacklogItem, PrismRag.Compilation", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace) =>
        new(await CompilationSeeds.RowAsync(host, workspace, "backlog",
            "INSERT INTO compile_backlog (id, tenant_id, dataset_id, kind, template_version_id, reason, enqueued_at, available_at, attempts, claimed_by, again) "
            + "VALUES (@id, @workspace, @other, 'wiki', @other, 'manual', now() + interval '1 day', now() + interval '1 day', 0, @secret, false)"));
}

/// <summary>A compile run of the tenant (Compilation); its error is the secret.</summary>
internal sealed class CompileRunSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Compilation.Domain.CompileRun, PrismRag.Compilation", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace) =>
        new(await CompilationSeeds.RowAsync(host, workspace, "compile-run",
            "INSERT INTO compile_runs (id, tenant_id, dataset_id, kind, status, template_version_id, counters, error, started_at) "
            + "VALUES (@id, @workspace, @other, 'wiki', 'failed', @other, '{}'::jsonb, @secret, now())"));
}

/// <summary>A cached extraction of the tenant (Compilation); its value is the secret.</summary>
internal sealed class CompilationCacheSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Compilation.Domain.CompilationCacheEntry, PrismRag.Compilation", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace) =>
        new(await CompilationSeeds.RowAsync(host, workspace, "compilation-cache",
            "INSERT INTO compilation_cache (tenant_id, key, value, created_at) VALUES (@workspace, @other::text, @secret, now())"));
}

/// <summary>The memory module's seeders: a memory shared with the tenant, made through the route, and its rows, as the tables' owner.</summary>
internal static class MemorySeeds
{
    public static async Task<(Guid Id, string Name)> MemoryAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        _ = host;
        var name = $"memory-{IdFactory.System.NewGuid():N}";
        using var created = await owner.SendAsync(HttpMethod.Post, "/rag/v1/memories", new { name, sharingScope = "workspace" }, workspace);
        return ((await RowSeeds.CreatedAsync(created)).GetProperty("id").GetGuid(), name);
    }
}

/// <summary>A memory of the tenant (Memory), shared with it, reached at <c>/rag/v1/memories/{memoryId}</c>; its name is the secret.</summary>
internal sealed class MemorySeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Memory.Domain.Memory, PrismRag.Memory", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var (id, name) = await MemorySeeds.MemoryAsync(host, owner, workspace);
        return new IsolationSeed(name, "memoryId", id.ToString());
    }
}

/// <summary>A raw message of a memory of the tenant (Memory); its content is the secret.</summary>
internal sealed class MemoryMessageSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Memory.Domain.MemoryMessage, PrismRag.Memory", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var (memory, _) = await MemorySeeds.MemoryAsync(host, owner, workspace);
        var secret = $"memory-message-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO memory_messages (id, tenant_id, memory_id, seq, role, content, at, size_bytes) VALUES (@id, @workspace, @memory, 1, 'user', @secret, now(), 40)",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("memory", memory), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>An item of a memory of the tenant (Memory), reached at <c>/rag/v1/memories/{memoryId}/items/{itemId}</c>; its content is the secret.</summary>
internal sealed class MemoryItemSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Memory.Domain.MemoryItem, PrismRag.Memory", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var (memory, _) = await MemorySeeds.MemoryAsync(host, owner, workspace);
        var item = IdFactory.System.NewGuid();
        var secret = $"memory-item-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO memory_items (id, tenant_id, memory_id, type, content, source_message_ids, at, size_bytes, created_at, updated_at) VALUES (@id, @workspace, @memory, 'semantic', @secret, '{}', now(), 40, now(), now())",
            ("id", item), ("workspace", workspace.Value), ("memory", memory), ("secret", secret));
        return new IsolationSeed(secret, "itemId", item.ToString());
    }
}

internal static class EvaluationSeeds
{
    public static async Task<(Guid Set, string Secret)> SetAsync(SecurityHost host, TenantId workspace)
    {
        var set = IdFactory.System.NewGuid();
        var secret = $"evaluation-set-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO evaluation_sets (id, tenant_id, dataset_id, name, cases, created_at, updated_at) VALUES (@id, @workspace, @dataset, @secret, '[]'::jsonb, now(), now())",
            ("id", set), ("workspace", workspace.Value), ("dataset", IdFactory.System.NewGuid()), ("secret", secret));
        return (set, secret);
    }
}

/// <summary>An evaluation set of a dataset of the tenant (Retrieval); its name is the secret.</summary>
internal sealed class EvaluationSetSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Retrieval.Evaluation.EvaluationSet, PrismRag.Retrieval", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace) =>
        new((await EvaluationSeeds.SetAsync(host, workspace)).Secret);
}

/// <summary>A run of an evaluation set of the tenant (Retrieval); its question is the secret.</summary>
internal sealed class EvaluationRunSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Retrieval.Evaluation.EvaluationRun, PrismRag.Retrieval", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var (set, _) = await EvaluationSeeds.SetAsync(host, workspace);
        var secret = $"evaluation-run-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO evaluation_runs (id, tenant_id, set_id, settings, metrics, cases, ran_at) VALUES (@id, @workspace, @set, '{}'::jsonb, '{}'::jsonb, jsonb_build_array(jsonb_build_object('question', @secret)), now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("set", set), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>A saved test query of the tenant (Retrieval); its question is the secret.</summary>
internal sealed class SavedQuerySeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Retrieval.Evaluation.SavedQuery, PrismRag.Retrieval", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var secret = $"saved-query-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO saved_queries (id, tenant_id, dataset_id, name, question, settings, created_at) VALUES (@id, @workspace, @dataset, 'Saved', @secret, '{}'::jsonb, now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("dataset", IdFactory.System.NewGuid()), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>The connectors module's seeders: a data source of the tenant, a link of it, and their rows, as the tables' owner.</summary>
internal static class ConnectorSeeds
{
    public static async Task<(Guid Id, string Name)> DataSourceAsync(SecurityHost host, TenantId workspace)
    {
        var id = IdFactory.System.NewGuid();
        var name = $"data-source-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO data_sources (id, tenant_id, connector_id, name, name_key, settings, status, created_at, updated_at) VALUES (@id, @workspace, 'fake', @secret, @secret, '{}'::jsonb, 'active', now(), now())",
            ("id", id), ("workspace", workspace.Value), ("secret", name));
        return (id, name);
    }

    public static async Task<(Guid Source, Guid Id, string Secret)> LinkAsync(SecurityHost host, TenantId workspace)
    {
        var (source, _) = await DataSourceAsync(host, workspace);
        var id = IdFactory.System.NewGuid();
        var secret = $"link-cursor-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO data_source_links (id, tenant_id, data_source_id, dataset_id, schedule, prune_schedule, auto_parse, allow_large_deletions, status, cursor, created_at, updated_at) "
            + "VALUES (@id, @workspace, @source, @dataset, '1d', '1d', true, false, 'active', @secret, now(), now())",
            ("id", id), ("workspace", workspace.Value), ("source", source), ("dataset", IdFactory.System.NewGuid()), ("secret", secret));
        return (source, id, secret);
    }
}

/// <summary>A data source of the tenant (Connectors), reached at <c>/rag/v1/data-sources/{dataSourceId}</c>; its name is the secret.</summary>
internal sealed class DataSourceSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Connectors.Domain.DataSource, PrismRag.Connectors", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var (id, name) = await ConnectorSeeds.DataSourceAsync(host, workspace);
        return new IsolationSeed(name, "dataSourceId", id.ToString());
    }
}

/// <summary>A link of a data source of the tenant to a dataset (Connectors), reached at <c>…/links/{linkId}</c>; its cursor is the secret.</summary>
internal sealed class DataSourceLinkSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Connectors.Domain.Link, PrismRag.Connectors", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var (_, id, secret) = await ConnectorSeeds.LinkAsync(host, workspace);
        return new IsolationSeed(secret, "linkId", id.ToString());
    }
}

/// <summary>A sync run of a link of the tenant (Connectors); its error is the secret.</summary>
internal sealed class SyncRunSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Connectors.Domain.SyncRun, PrismRag.Connectors", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var (_, link, _) = await ConnectorSeeds.LinkAsync(host, workspace);
        var secret = $"sync-run-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO sync_runs (id, tenant_id, link_id, kind, status, counters, error, started_at) VALUES (@id, @workspace, @link, 'sync', 'failed', '{}'::jsonb, @secret, now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("link", link), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>An item a link of the tenant brought in (Connectors); its external id is the secret.</summary>
internal sealed class SourceItemSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Connectors.Domain.SourceItemRecord, PrismRag.Connectors", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var (_, link, _) = await ConnectorSeeds.LinkAsync(host, workspace);
        var secret = $"source-item-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO source_items (id, tenant_id, link_id, external_id, document_id, permissions, updated_at) VALUES (@id, @workspace, @link, @secret, @document, '[]'::jsonb, now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("link", link), ("secret", secret), ("document", IdFactory.System.NewGuid()));
        return new IsolationSeed(secret);
    }
}

/// <summary>An outbound webhook subscription of the tenant (Platform), reached at <c>/rag/v1/webhook-subscriptions/{subscriptionId}</c>; its name is the secret.</summary>
internal sealed class WebhookSubscriptionSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Platform.Domain.WebhookSubscription, PrismRag.Platform", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var id = IdFactory.System.NewGuid();
        var secret = $"subscription-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO webhook_subscriptions (id, tenant_id, name, url, events, secret_ref, enabled, created_by, created_at, updated_at) "
            + "VALUES (@id, @workspace, @secret, 'https://receiver.example/hook', ARRAY['document.ingested'], 'seeded', false, @owner, now(), now())",
            ("id", id), ("workspace", workspace.Value), ("secret", secret), ("owner", owner.User));
        return new IsolationSeed(secret, "subscriptionId", id.ToString());
    }
}

/// <summary>A delivery of an outbound webhook of the tenant (Platform); its event id is the secret, written as the table's owner.</summary>
internal sealed class WebhookDeliverySeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Platform.Domain.WebhookDelivery, PrismRag.Platform", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var delivery = IdFactory.System.NewGuid();
        var secret = $"delivery-{IdFactory.System.NewGuid():N}";
        await RowSeeds.ExecuteAsync(
            host,
            "WITH made AS (INSERT INTO webhook_subscriptions (id, tenant_id, name, url, events, secret_ref, enabled, created_by, created_at, updated_at) "
            + "VALUES (gen_random_uuid(), @workspace, 'Seeded', 'https://receiver.example/hook', ARRAY['document.ingested'], 'seeded', false, @owner, now(), now()) RETURNING id) "
            + "INSERT INTO webhook_deliveries (id, tenant_id, subscription_id, event_id, event_type, body, status, attempts, created_at, retry_until) "
            + "SELECT @delivery, @workspace, id, @secret, 'document.ingested', '{}'::jsonb, 'failed', 1, now(), now() FROM made",
            ("delivery", delivery), ("workspace", workspace.Value), ("secret", secret), ("owner", owner.User));
        return new IsolationSeed(secret, "deliveryId", delivery.ToString());
    }
}

/// <summary>A quota limit of the tenant (Platform); a hard limit no other tenant has is the secret, written as the table's owner.</summary>
internal sealed class QuotaLimitSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Platform.Domain.QuotaLimit, PrismRag.Platform", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var limit = 7_100_000_000_000 + (IdFactory.System.NewGuid().GetHashCode() & 0x3FFFFFFF);
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO quotas (tenant_id, kind, soft_limit, hard_limit, updated_at) VALUES (@workspace, 'documents', NULL, @limit, now()) "
            + "ON CONFLICT (tenant_id, kind) DO UPDATE SET hard_limit = EXCLUDED.hard_limit",
            ("workspace", workspace.Value), ("limit", limit));
        return new IsolationSeed(limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}

/// <summary>A quota counter of the tenant (Platform); a month's use no other tenant has is the secret, written as the table's owner.</summary>
internal sealed class QuotaCounterSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Platform.Domain.QuotaCounter, PrismRag.Platform", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, TenantId workspace)
    {
        var used = 7_200_000_000_000 + (IdFactory.System.NewGuid().GetHashCode() & 0x3FFFFFFF);
        // The suite's own uploads may have counted storage this month already: the seeded use replaces it.
        await RowSeeds.ExecuteAsync(
            host,
            "INSERT INTO quota_usage (tenant_id, kind, period_start, used, updated_at) VALUES (@workspace, 'storage', date_trunc('month', now())::date, @used, now()) "
            + "ON CONFLICT (tenant_id, kind, period_start) DO UPDATE SET used = EXCLUDED.used",
            ("workspace", workspace.Value), ("used", used));
        return new IsolationSeed(used.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}

/// <summary>The rules of the isolation suite.</summary>
internal static class IsolationSuite
{
    /// <summary>
    /// The route values that name a resource within the caller's own tenant, such as a template's name: a request that
    /// writes under one acts on the caller's own resource of that name, so they are probed with reads only.
    /// </summary>
    public static IReadOnlySet<string> NameValues { get; } = new HashSet<string>(StringComparer.Ordinal) { "name", "kind", "number", "version", "path" };

    /// <summary>The seeders there are. A module that adds a tenant-owned entity adds its seeder here.</summary>
    public static IReadOnlyList<IIsolationSeeder> Seeders { get; } =
    [
        new OperationSeeder(), new WorkspaceSettingSeeder(), new QuotaLimitSeeder(), new QuotaCounterSeeder(), new WebhookSubscriptionSeeder(), new WebhookDeliverySeeder(),
        new TemplateSeeder(), new TemplateVersionSeeder(), new SkillSeeder(), new SkillVersionSeeder(), new SkillFileSeeder(),
        new DatasetSeeder(), new DatasetTemplatePinSeeder(), new DocumentSeeder(), new BlobSeeder(), new DocumentGenerationSeeder(), new DatasetRowSeeder(), new ChunkOverrideSeeder(),
        new FolderSeeder(), new StoredFileSeeder(), new UploadSessionSeeder(), new QuarantinedUploadSeeder(), new ResourceGrantSeeder(),
        new IngestionRunSeeder(), new StageRunSeeder(), new IngestionMessageSeeder(), new EmbeddingCacheEntrySeeder(), new EnrichmentCacheEntrySeeder(), new SearchOperationSeeder(),
        new ArtifactSeeder(), new ArtifactEdgeSeeder(), new CompileBacklogSeeder(), new CompileRunSeeder(), new CompilationCacheSeeder(),
        new MemorySeeder(), new MemoryMessageSeeder(), new MemoryItemSeeder(),
        new EvaluationSetSeeder(), new EvaluationRunSeeder(), new SavedQuerySeeder(),
        new DataSourceSeeder(), new DataSourceLinkSeeder(), new SyncRunSeeder(), new SourceItemSeeder(),
    ];

    /// <summary>The product's assemblies: every PrismRag assembly beside the tests that is not a test, a fixture or the test kit.</summary>
    public static IReadOnlyList<Assembly> ProductAssemblies() =>
        [.. Directory.GetFiles(AppContext.BaseDirectory, "PrismRag.*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => name is not null && !name.EndsWith(".Tests", StringComparison.Ordinal) && !name.StartsWith("PrismRag.Testing", StringComparison.Ordinal)
                && !name.StartsWith("PrismRag.Fixtures", StringComparison.Ordinal) && name != "PrismRag.Conformance")
            .Select(name => Assembly.Load(name!))];

    /// <summary>The tenant-owned entity types without a seeder: each one fails the suite.</summary>
    public static IReadOnlyList<string> Unseeded(IEnumerable<Assembly> assemblies, IEnumerable<IIsolationSeeder> seeders)
    {
        var seeded = seeders.Select(seeder => seeder.EntityType).ToHashSet();
        return
        [
            .. assemblies.SelectMany(Loadable)
                .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(ITenantOwned).IsAssignableFrom(type) && !seeded.Contains(type))
                .Select(type => $"{type.FullName} is owned by a tenant and has no isolation seeder.")
                .Order(StringComparer.Ordinal),
        ];
    }

    private static IEnumerable<Type> Loadable(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.OfType<Type>();
        }
    }
}

/// <summary>
/// The isolation suite (design document 07, threat T1): every route that names a tenant's resource, called by a member of
/// tenant A with tenant B's ids, answers 404 or 403 and nothing of B.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed partial class IsolationSuiteTests(PostgresFixture server) : IAsyncLifetime
{
    private SecurityHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await SecurityHost.StartAsync(server);

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Routes_naming_a_tenants_resource__called_with_another_tenants_ids__answer_nothing_of_it()
    {
        var alice = await _host.SignUpAsync("alice");
        var bob = await _host.SignUpAsync("bob");
        var bobsMember = await _host.SignUpAsync("bobs-member");
        await SecurityHost.TeamAsync(alice, "Alpha");
        var secretName = $"Bravo-{IdFactory.System.NewGuid():N}";
        var bravo = await SecurityHost.TeamAsync(bob, secretName, (bobsMember, "editor"));
        var secrets = new List<string> { bob.Email, bobsMember.Email };
        var ids = new Dictionary<string, string>(StringComparer.Ordinal) { ["tenant"] = bravo.ToString() };
        foreach (var seeder in IsolationSuite.Seeders)
        {
            var seed = await seeder.SeedAsync(_host, bob, bravo);
            secrets.Add(seed.Secret);
            if (seed.RouteValue is { } name)
            {
                ids[name] = seed.Id!;
            }

            foreach (var (more, value) in seed.More ?? new Dictionary<string, string>())
            {
                ids[more] = value;
            }
        }

        var failures = new List<string>();

        // Every route that names a resource a seeder made in B, or B itself.
        var routes = _host.Routes.Where(route => Values(route.Pattern).Any(ids.ContainsKey)).ToList();
        routes.Should().NotBeEmpty();

        // Alice asks with her token, and with a key of her own tenant that holds every scope (WP-9.10): a key is bound
        // to its tenant, and no route reaches past it.
        var alphaKey = await _host.KeyAsync(alice, await SecurityHost.PersonalWorkspaceOfAsync(alice, "Alpha"), "datasets:read", "datasets:write", "agents:run", "admin");
        foreach (var caller in new[] { alice, alphaKey })
        {
            foreach (var route in routes)
            {
                // A route named only by names within the tenant (a template's) writes the caller's own: it is read only.
                var byNameOnly = Values(route.Pattern).Where(ids.ContainsKey).All(IsolationSuite.NameValues.Contains);
                foreach (var method in route.Methods.Where(method => !byNameOnly || method is "GET"))
                {
                    var path = RouteValue().Replace(route.Pattern, match => ids.TryGetValue(match.Groups["name"].Value, out var id) ? id : "x");
                    using var response = await caller.SendAsync(new HttpMethod(method), path);
                    var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                    if (response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.Forbidden))
                    {
                        failures.Add($"{method} {route.Pattern} as {caller}: answered {(int)response.StatusCode}");
                    }

                    failures.AddRange(secrets.Where(secret => body.Contains(secret, StringComparison.OrdinalIgnoreCase)).Select(secret => $"{method} {route.Pattern} as {caller}: the answer holds '{secret}'"));
                }
            }
        }

        // The key names B in the header, on every route that acts in the tenant of the request: refused, and nothing of B.
        foreach (var route in _host.Routes.Where(route => route.Methods.Contains("GET") && !route.Pattern.Contains('{', StringComparison.Ordinal) && route.Pattern.StartsWith("/rag/v1/", StringComparison.Ordinal) && route.Security is PermissionEndpoint))
        {
            using var response = await alphaKey.SendAsync(HttpMethod.Get, route.Pattern, workspace: bravo);
            var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            if (response.IsSuccessStatusCode)
            {
                failures.Add($"GET {route.Pattern} by a key of A naming B: answered {(int)response.StatusCode}");
            }

            failures.AddRange(secrets.Where(secret => body.Contains(secret, StringComparison.OrdinalIgnoreCase)).Select(secret => $"GET {route.Pattern} by a key of A naming B: the answer holds '{secret}'"));
        }

        failures.Should().BeEmpty();
        (await bob.SendAsync(HttpMethod.Get, "/rag/v1/datasets", workspace: bravo)).StatusCode.Should().Be(HttpStatusCode.OK, "the calls changed nothing of B");
    }

    private static IEnumerable<string> Values(string pattern) => RouteValue().Matches(pattern).Select(match => match.Groups["name"].Value);

    [GeneratedRegex(@"\{\*{0,2}(?<name>\w+)(:[^}]*)?\}")]
    private static partial Regex RouteValue();
}

/// <summary>
/// The isolation suite's own rules, which need no host: every tenant-owned entity of the product has a seeder, and the rule
/// finds one that has none.
/// </summary>
[Trait("Category", "Unit")]
public sealed class IsolationSuiteRuleTests
{
    [Fact]
    public void Every_tenant_owned_entity__has_an_isolation_seeder() =>
        IsolationSuite.Unseeded(IsolationSuite.ProductAssemblies(), IsolationSuite.Seeders).Should().BeEmpty();

    [Fact]
    public void Rule__finds_a_tenant_owned_entity_without_a_seeder()
    {
        var unseeded = IsolationSuite.Unseeded([typeof(IsolationSuiteRuleTests).Assembly], IsolationSuite.Seeders);

        unseeded.Should().ContainSingle().Which.Should().Contain(nameof(Forgotten));
        IsolationSuite.ProductAssemblies().Select(assembly => assembly.GetName().Name).Should().Contain(["PrismRag.Access", "PrismRag.Infrastructure", "PrismRag.Templates"]).And.NotContain("PrismRag.Security.Tests");
    }

    /// <summary>A tenant-owned entity nobody seeds: the rule must find it.</summary>
    internal sealed class Forgotten : ITenantOwned
    {
        public TenantId TenantId { get; init; }
    }
}
