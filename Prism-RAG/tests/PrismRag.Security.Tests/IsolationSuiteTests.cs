using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Operations;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Platform.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Security.Tests;

/// <summary>
/// Puts a resource of a workspace-owned kind into a workspace, for the isolation suite to look for from another one.
/// Each workspace-owned entity of the product has one, which <see cref="IsolationSuite.Unseeded"/> checks.
/// </summary>
internal interface IIsolationSeeder
{
    /// <summary>The workspace-owned entity the seeder makes.</summary>
    Type EntityType { get; }

    /// <summary>Makes one in the workspace, as its owner.</summary>
    Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace);
}

/// <summary>What a seeder made: a text that must never appear in another workspace's answers, and the route value that names it, if a route does.</summary>
/// <param name="Secret">The text.</param>
/// <param name="RouteValue">The name of the route value, such as <c>operationId</c>.</param>
/// <param name="Id">Its value.</param>
internal sealed record IsolationSeed(string Secret, string? RouteValue = null, string? Id = null);

/// <summary>An operation of the workspace (Platform), reached at <c>/api/v1/operations/{operationId}</c>.</summary>
internal sealed class OperationSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Platform.Domain.Operation, PrismRag.Platform", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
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

/// <summary>A setting of the workspace (Platform), under the suite's own setting of workspace scope.</summary>
internal sealed class WorkspaceSettingSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Platform.Domain.WorkspaceSetting, PrismRag.Platform", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var value = $"seeded-{IdFactory.System.NewGuid():N}";
        (await host.App.Services.GetRequiredService<ISettings>().SetAsync(SecurityHost.WorkspaceNote, value, workspace, TestContext.Current.CancellationToken)).IsSuccess.Should().BeTrue();
        return new IsolationSeed(value);
    }
}

/// <summary>The models module's seeders: they work through the routes, as the workspace's owner, with the scripted provider.</summary>
internal static class ModelSeeds
{
    public static async Task<(Guid Id, string Name)> InstanceAsync(Caller owner, WorkspaceId workspace)
    {
        var name = $"seeded-{IdFactory.System.NewGuid():N}";
        using var created = await owner.SendAsync(HttpMethod.Post, "/api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name, apiKey = ScriptedModelProvider.ValidKey }, workspace);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return ((await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(created)).GetProperty("id").GetGuid(), name);
    }
}

/// <summary>The conversations module's seeders: they work through the routes, with the scripted provider's chat model.</summary>
internal static class ConversationSeeds
{
    public static async Task<(string Id, string Name)> AssistantAsync(Caller creator, WorkspaceId workspace, Caller? integrations = null)
    {
        // The instance is made by someone who manages the workspace's integrations: the creator, unless told otherwise.
        var (_, instance) = await ModelSeeds.InstanceAsync(integrations ?? creator, workspace);
        var name = $"seeded-{IdFactory.System.NewGuid():N}";
        using var created = await creator.SendAsync(HttpMethod.Post, "/api/v1/assistants", new { name, chatModel = $"{ScriptedModelProvider.ChatModel}@{instance}@{ScriptedModelProvider.ProviderId}" }, workspace);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return ((await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(created)).GetProperty("id").GetString()!, name);
    }

    public static async Task<(string Id, string Title)> ConversationAsync(Caller creator, WorkspaceId workspace)
    {
        var (assistant, _) = await AssistantAsync(creator, workspace);
        var title = $"seeded-{IdFactory.System.NewGuid():N}";
        using var created = await creator.SendAsync(HttpMethod.Post, $"/api/v1/assistants/{assistant}/conversations", new { title }, workspace);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return ((await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(created)).GetProperty("id").GetString()!, title);
    }
}

/// <summary>An assistant of the workspace (Conversations), reached at <c>/api/v1/assistants/{assistantId}</c>.</summary>
internal sealed class AssistantSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Conversations.Domain.Assistant, PrismRag.Conversations", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (id, name) = await ConversationSeeds.AssistantAsync(owner, workspace);
        return new IsolationSeed(name, "assistantId", id);
    }
}

/// <summary>An image attached to an assistant's conversations (Conversations); its file name is the secret.</summary>
internal sealed class ChatAttachmentSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Conversations.Domain.ChatAttachment, PrismRag.Conversations", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (assistant, _) = await ConversationSeeds.AssistantAsync(owner, workspace);
        var name = $"seeded-{IdFactory.System.NewGuid():N}.png";
        using var content = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        using var uploaded = await owner.SendAsync(HttpMethod.Post, $"/api/v1/assistants/{assistant}/attachments?name={name}", content, workspace);
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return new IsolationSeed(name);
    }
}

/// <summary>A conversation of the workspace (Conversations), reached at <c>/api/v1/assistants/{assistantId}/conversations/{conversationId}</c>; its title is the secret.</summary>
internal sealed class ConversationSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Conversations.Domain.Conversation, PrismRag.Conversations", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (id, title) = await ConversationSeeds.ConversationAsync(owner, workspace);
        return new IsolationSeed(title, "conversationId", id);
    }
}

/// <summary>
/// A message of a conversation of the workspace (Conversations); its content is the secret. The completion service
/// writes messages (WP-4.8), so the seed is written as the table's owner.
/// </summary>
internal sealed class MessageSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Conversations.Domain.Message, PrismRag.Conversations", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (conversation, _) = await ConversationSeeds.ConversationAsync(owner, workspace);
        var secret = $"message-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO messages (id, workspace_id, conversation_id, seq, role, content, citations, \"references\", created_at) "
            + "VALUES (@id, @workspace, @conversation, 1, 'user', @secret, '[]'::jsonb, '[]'::jsonb, now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("conversation", ConversationId.Parse(conversation).Value), ("secret", secret));
        return new IsolationSeed(secret);
    }
}
/// <summary>The knowledge module's seeders: they work through the routes, as the workspace's owner, with the scripted provider's embedding model.</summary>
internal static class KnowledgeSeeds
{
    public static async Task<(string Id, string Name)> DatasetAsync(Caller owner, WorkspaceId workspace, string sharingScope = "private", Caller? integrations = null)
    {
        // The instance is made by someone who manages the workspace's integrations: the dataset's owner, unless told otherwise.
        var (_, instance) = await ModelSeeds.InstanceAsync(integrations ?? owner, workspace);
        var name = $"seeded-{IdFactory.System.NewGuid():N}";
        using var created = await owner.SendAsync(HttpMethod.Post, "/api/v1/datasets", new { name, sharingScope, embeddingModel = $"{ScriptedModelProvider.EmbeddingModel}@{instance}@{ScriptedModelProvider.ProviderId}" }, workspace);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return ((await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(created)).GetProperty("id").GetString()!, name);
    }
}

/// <summary>A dataset of the workspace (Knowledge), reached at <c>/api/v1/datasets/{datasetId}</c>.</summary>
internal sealed class DatasetSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.Dataset, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        // Shared with its workspace, so that only the workspace boundary keeps it from another one.
        var (id, name) = await KnowledgeSeeds.DatasetAsync(owner, workspace, "workspace");
        return new IsolationSeed(name, "datasetId", id);
    }
}

/// <summary>The documents of the knowledge seeders: uploaded through the route, to a dataset shared with the workspace.</summary>
internal static class DocumentSeeds
{
    public static async Task<(string Dataset, string Document, string Name)> UploadAsync(Caller owner, WorkspaceId workspace)
    {
        var (dataset, _) = await KnowledgeSeeds.DatasetAsync(owner, workspace, "workspace");
        var name = $"seeded-{IdFactory.System.NewGuid():N}.txt";
        using var body = new MultipartFormDataContent();
        body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes($"content {name}")), "files", name);
        using var uploaded = await owner.SendAsync(HttpMethod.Post, $"/api/v1/datasets/{dataset}/documents", body, workspace);
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var document = (await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(uploaded)).EnumerateArray().Single().GetProperty("id").GetString()!;
        return (dataset, document, name);
    }
}

/// <summary>A document of the workspace (Knowledge), reached at <c>/api/v1/datasets/{datasetId}/documents/{documentId}</c>.</summary>
internal sealed class DocumentSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.Document, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (_, document, name) = await DocumentSeeds.UploadAsync(owner, workspace);
        return new IsolationSeed(name, "documentId", document);
    }
}

/// <summary>The stored file of a document of the workspace (Knowledge); its hash is the secret.</summary>
internal sealed class BlobSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.Blob, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (_, _, name) = await DocumentSeeds.UploadAsync(owner, workspace);
        return new IsolationSeed(ContentHash.OfString($"content {name}").ToHex());
    }
}

/// <summary>
/// A grant on a dataset of the workspace (Identity, WP-10.2), reached at <c>/api/v1/datasets/{datasetId}/grants/{grantId}</c>; the
/// grant's id is the secret, as nothing else of it is the workspace's own text.
/// </summary>
internal sealed class ResourceGrantSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Identity.Domain.ResourceGrant, PrismRag.Identity", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (dataset, _) = await KnowledgeSeeds.DatasetAsync(owner, workspace, "workspace");
        using var granted = await owner.SendAsync(HttpMethod.Post, $"/api/v1/datasets/{dataset}/grants", new { principalKind = "user", principalId = owner.User.ToString(), role = "admin" }, workspace);
        granted.StatusCode.Should().Be(HttpStatusCode.OK, await granted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var id = (await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(granted)).GetProperty("id").GetString()!;
        return new IsolationSeed(id, "grantId", id);
    }
}

/// <summary>An upload session of the workspace (Knowledge), reached at <c>/api/v1/datasets/{datasetId}/uploads/{uploadId}</c>; its file name is the secret.</summary>
internal sealed class UploadSessionSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Application.UploadSession, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (dataset, _) = await KnowledgeSeeds.DatasetAsync(owner, workspace, "workspace");
        var name = $"seeded-upload-{IdFactory.System.NewGuid():N}.txt";
        using var body = System.Net.Http.Json.JsonContent.Create(new { fileName = name });
        using var created = await owner.SendAsync(HttpMethod.Post, $"/api/v1/datasets/{dataset}/uploads", body, workspace);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var session = (await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(created)).GetProperty("id").GetString()!;
        return new IsolationSeed(name, "uploadId", session);
    }
}

/// <summary>A generation of a document of the workspace (Knowledge), which ingestion writes; written here as the table's owner.</summary>
internal sealed class DocumentGenerationSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.DocumentGeneration, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (_, document, _) = await DocumentSeeds.UploadAsync(owner, workspace);
        var secret = $"generation-{IdFactory.System.NewGuid():N}";
        await using var connection = new Npgsql.NpgsqlConnection(host.Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var insert = new Npgsql.NpgsqlCommand(
            "INSERT INTO document_generations (id, workspace_id, document_id, generation, state, config_hash, content_hash, chunk_count) "
            + "VALUES (@id, @workspace, @document, 1, 'Building', @secret, @secret, 0)",
            connection);
        insert.Parameters.AddWithValue("id", IdFactory.System.NewGuid());
        insert.Parameters.AddWithValue("workspace", workspace.Value);
        insert.Parameters.AddWithValue("document", DocumentId.Parse(document).Value);
        insert.Parameters.AddWithValue("secret", secret[..Math.Min(secret.Length, 64)]);
        await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return new IsolationSeed(secret[..Math.Min(secret.Length, 64)]);
    }
}

/// <summary>A row of a Table-template document in the relational projection (Knowledge), which ingestion writes; written here as the table's owner, its value the secret.</summary>
internal sealed class DatasetRowSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.DatasetRowRecord, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (dataset, document, _) = await DocumentSeeds.UploadAsync(owner, workspace);
        var secret = $"row-{IdFactory.System.NewGuid():N}";
        await using var connection = new Npgsql.NpgsqlConnection(host.Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var insert = new Npgsql.NpgsqlCommand(
            "INSERT INTO dataset_rows (id, workspace_id, dataset_id, document_id, generation, row_index, fields) "
            + "VALUES (@id, @workspace, @dataset, @document, 1, 0, @fields::jsonb)",
            connection);
        insert.Parameters.AddWithValue("id", IdFactory.System.NewGuid());
        insert.Parameters.AddWithValue("workspace", workspace.Value);
        insert.Parameters.AddWithValue("dataset", DatasetId.Parse(dataset).Value);
        insert.Parameters.AddWithValue("document", DocumentId.Parse(document).Value);
        insert.Parameters.AddWithValue("fields", System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["Name"] = secret }));
        await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return new IsolationSeed(secret);
    }
}

/// <summary>A folder of the workspace's file manager (Knowledge), reached at <c>/api/v1/folders/{folderId}</c>.</summary>
internal sealed class FolderSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.Folder, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var name = $"folder-{IdFactory.System.NewGuid():N}";
        using var created = await owner.SendAsync(HttpMethod.Post, "/api/v1/folders", new { name }, workspace);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var id = (await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(created)).GetProperty("id").GetString()!;
        return new IsolationSeed(name, "folderId", id);
    }
}

/// <summary>A file of the workspace's file manager (Knowledge), reached at <c>/api/v1/files/{fileId}</c>.</summary>
internal sealed class StoredFileSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.StoredFile, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var name = $"file-{IdFactory.System.NewGuid():N}.txt";
        using var body = new MultipartFormDataContent();
        body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes($"content {name}")), "files", name);
        using var uploaded = await owner.SendAsync(HttpMethod.Post, "/api/v1/files", body, workspace);
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var id = (await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(uploaded)).EnumerateArray().Single().GetProperty("id").GetString()!;
        return new IsolationSeed(name, "fileId", id);
    }
}

/// <summary>A manual change to a chunk of a document of the workspace (Knowledge, FR-CHK-003…006).</summary>
internal sealed class ChunkOverrideSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.ChunkOverride, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (dataset, document, _) = await DocumentSeeds.UploadAsync(owner, workspace);
        var secret = $"chunk-{IdFactory.System.NewGuid():N}";
        await using var connection = new Npgsql.NpgsqlConnection(host.Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var insert = new Npgsql.NpgsqlCommand(
            "INSERT INTO chunk_overrides (id, workspace_id, dataset_id, document_id, generation, chunk_id, kind, patch, created_at, updated_at) "
            + "VALUES (@id, @workspace, @dataset, @document, 1, 'c1', 'edit', @patch::jsonb, now(), now())",
            connection);
        insert.Parameters.AddWithValue("id", IdFactory.System.NewGuid());
        insert.Parameters.AddWithValue("workspace", workspace.Value);
        insert.Parameters.AddWithValue("dataset", DatasetId.Parse(dataset).Value);
        insert.Parameters.AddWithValue("document", DocumentId.Parse(document).Value);
        insert.Parameters.AddWithValue("patch", System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["text"] = secret }));
        await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return new IsolationSeed(secret);
    }
}

/// <summary>A provider instance of the workspace (Models), reached at <c>/api/v1/provider-instances/{instanceId}</c>.</summary>
internal sealed class ProviderInstanceSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Models.Domain.ProviderInstance, PrismRag.Models", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (id, name) = await ModelSeeds.InstanceAsync(owner, workspace);
        return new IsolationSeed(name, "instanceId", id.ToString());
    }
}

/// <summary>A model added by hand to an instance of the workspace (Models), reached at <c>…/models/{model}</c>.</summary>
internal sealed class InstanceModelSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Models.Domain.InstanceModel, PrismRag.Models", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (id, _) = await ModelSeeds.InstanceAsync(owner, workspace);
        var model = $"seeded-model-{IdFactory.System.NewGuid():N}";
        using var added = await owner.SendAsync(HttpMethod.Post, $"/api/v1/provider-instances/{id}/models", new { name = model, capabilities = new[] { "chat" }, contextWindow = 4096 }, workspace);
        added.StatusCode.Should().Be(HttpStatusCode.Created, await added.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return new IsolationSeed(model, "model", model);
    }
}

/// <summary>A default model of the workspace (Models), which names an instance the seeder makes.</summary>
internal sealed class DefaultModelSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Models.Domain.DefaultModel, PrismRag.Models", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (_, name) = await ModelSeeds.InstanceAsync(owner, workspace);
        using var set = await owner.SendAsync(HttpMethod.Put, "/api/v1/default-models/chat", new { model = $"{ScriptedModelProvider.ChatModel}@{name}@{ScriptedModelProvider.ProviderId}" }, workspace);
        set.StatusCode.Should().Be(HttpStatusCode.OK, await set.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return new IsolationSeed(name);
    }
}

/// <summary>A model group of the workspace (Models), reached at <c>/api/v1/model-groups/{groupId}</c>, whose member is a model of an instance the seeder makes.</summary>
internal sealed class ModelGroupSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Models.Domain.ModelGroup, PrismRag.Models", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (_, instance) = await ModelSeeds.InstanceAsync(owner, workspace);
        var name = $"seeded-group-{IdFactory.System.NewGuid():N}";
        using var created = await owner.SendAsync(HttpMethod.Post, "/api/v1/model-groups", new { name, members = new[] { $"{ScriptedModelProvider.ChatModel}@{instance}@{ScriptedModelProvider.ProviderId}" } }, workspace);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return new IsolationSeed(name, "groupId", (await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(created)).GetProperty("id").GetString());
    }
}

/// <summary>A usage event of the workspace (Models), reported at <c>/api/v1/workspaces/{workspaceId}/usage</c>; written through the host's usage sink.</summary>
internal sealed class UsageEventSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Models.Usage.UsageEventRow, PrismRag.Models", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var secret = $"usage-feature-{IdFactory.System.NewGuid():N}";
        await host.App.Services.GetRequiredService<IUsageSink>().WriteAsync(
            [new UsageRecord { Workspace = workspace, Kind = UsageKind.Chat, Provider = "scripted", Model = "scripted-chat", Source = secret, OccurredAt = TimeProvider.System.GetUtcNow(), InputTokens = 1 }],
            TestContext.Current.CancellationToken);
        return new IsolationSeed(secret);
    }
}

/// <summary>A day of the workspace's usage (Models), reported with the events; the scheduler rolls it up, so the seed is written as the table's owner.</summary>
internal sealed class UsageDailySeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Models.Usage.UsageDailyRow, PrismRag.Models", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var secret = $"usage-daily-{IdFactory.System.NewGuid():N}";
        await using var connection = new Npgsql.NpgsqlConnection(host.Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var insert = new Npgsql.NpgsqlCommand(
            "INSERT INTO usage_daily (workspace_id, day, kind, feature, provider, instance, model, user_id, calls, failures, input_tokens, output_tokens, cached_tokens, reasoning_tokens, duration_ms, updated_at) "
            + "VALUES (@workspace, current_date, 'chat', @feature, 'scripted', 'main', 'scripted-chat', '00000000-0000-0000-0000-000000000000', 1, 0, 1, 1, 0, 0, 1, now())",
            connection);
        insert.Parameters.AddWithValue("workspace", workspace.Value);
        insert.Parameters.AddWithValue("feature", secret);
        await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return new IsolationSeed(secret);
    }
}

/// <summary>
/// The run tables of the AI runtime (WP-3.6), which no route reaches yet: the run service and the built-in host write
/// them, so the seeds are written as the tables' owner, each with a secret no other workspace may see.
/// </summary>
internal static class RunSeeds
{
    public static async Task<(Guid Run, string Secret)> RunAsync(SecurityHost host, WorkspaceId workspace, string stem)
    {
        var run = IdFactory.System.NewGuid();
        var secret = $"{stem}-{IdFactory.System.NewGuid():N}";
        await ExecuteAsync(
            host,
            "INSERT INTO runs (id, workspace_id, kind, definition_ref, definition_hash, status, inputs, step_count, cancel_requested, created_at) "
            + "VALUES (@run, @workspace, 'pipeline', @secret, 'hash', 'queued', '{}'::jsonb, 0, false, now())",
            ("run", run), ("workspace", workspace.Value), ("secret", secret));
        return (run, secret);
    }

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
}

/// <summary>A workflow run of the workspace (AI runtime); the definition it runs is the secret.</summary>
internal sealed class RunSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.AI.Runs.Run, PrismRag.AI", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace) =>
        new((await RunSeeds.RunAsync(host, workspace, "run")).Secret);
}

/// <summary>An event of a run of the workspace (AI runtime); its data holds the secret.</summary>
internal sealed class RunEventSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.AI.Runs.RunEventRow, PrismRag.AI", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (run, _) = await RunSeeds.RunAsync(host, workspace, "run-of-event");
        var secret = $"run-event-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO run_events (run_id, seq, at, workspace_id, type, data) VALUES (@run, 1, now(), @workspace, 'custom', jsonb_build_object('secret', @secret::text))",
            ("run", run), ("workspace", workspace.Value), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>A request a run of the workspace waits for (AI runtime); its port is the secret.</summary>
internal sealed class PendingRequestSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.AI.Runs.PendingRequestRow, PrismRag.AI", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (run, _) = await RunSeeds.RunAsync(host, workspace, "run-of-request");
        var secret = $"await:request-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO pending_requests (run_id, request_id, workspace_id, port_id, kind, payload, created_at) VALUES (@run, 'r1', @workspace, @secret, 'input', '{}'::jsonb, now())",
            ("run", run), ("workspace", workspace.Value), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>An effect a run of the workspace began (AI runtime); its key is the secret.</summary>
internal sealed class RunEffectSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.AI.Runs.RunEffectRow, PrismRag.AI", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (run, _) = await RunSeeds.RunAsync(host, workspace, "run-of-effect");
        var secret = $"effect-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO run_effects (run_id, effect_key, workspace_id, started_at) VALUES (@run, @secret, @workspace, now())",
            ("run", run), ("workspace", workspace.Value), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>A checkpoint of a run of the workspace (AI runtime); its envelope holds the secret.</summary>
internal sealed class WorkflowCheckpointSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.AI.Runs.WorkflowCheckpointRow, PrismRag.AI", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (run, _) = await RunSeeds.RunAsync(host, workspace, "run-of-checkpoint");
        var secret = $"checkpoint-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO workflow_checkpoints (run_id, checkpoint_id, workspace_id, created_at, envelope, payload) VALUES (@run, @checkpoint, @workspace, now(), jsonb_build_object('definitionHash', @secret::text), '\\x00'::bytea)",
            ("run", run), ("checkpoint", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>The ingestion tables (WP-3.10), which the ingestion service and its worker write; seeded as the tables' owner.</summary>
internal static class IngestionSeeds
{
    public static async Task<Guid> RunAsync(SecurityHost host, WorkspaceId workspace, string error)
    {
        var run = IdFactory.System.NewGuid();
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO ingestion_runs (id, workspace_id, document_id, dataset_id, trigger, pipeline_ref, config_hash, target_generation, status, progress, attempt, cancel_requested, error, counters, version, created_at) "
            + "VALUES (@run, @workspace, @document, @dataset, 'manual', 'builtin:general', 'hash', 1, 'failed', 0, 1, false, @error, '{}'::jsonb, 1, now())",
            ("run", run), ("workspace", workspace.Value), ("document", IdFactory.System.NewGuid()), ("dataset", IdFactory.System.NewGuid()), ("error", error));
        return run;
    }
}

/// <summary>An ingestion run of the workspace, reached at <c>/api/v1/ingestion-runs/{runId}</c>; its error is the secret.</summary>
internal sealed class IngestionRunSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Ingestion.Domain.IngestionRun, PrismRag.Ingestion", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var secret = $"ingestion-run-{IdFactory.System.NewGuid():N}";
        var run = await IngestionSeeds.RunAsync(host, workspace, secret);
        return new IsolationSeed(secret, "runId", run.ToString());
    }
}

/// <summary>A stage of an ingestion run of the workspace; its error is the secret.</summary>
internal sealed class StageRunSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Ingestion.Domain.StageRun, PrismRag.Ingestion", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var run = await IngestionSeeds.RunAsync(host, workspace, "stage-owner");
        var secret = $"ingestion-stage-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO ingestion_stage_runs (run_id, position, workspace_id, stage, status, started_at, counters, warnings, error) VALUES (@run, 0, @workspace, 'parse', 'Failed', now(), '{}'::jsonb, '[]'::jsonb, @secret)",
            ("run", run), ("workspace", workspace.Value), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>A message of an ingestion run of the workspace; its text is the secret.</summary>
internal sealed class IngestionMessageSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Ingestion.Infrastructure.IngestionMessage, PrismRag.Ingestion", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var run = await IngestionSeeds.RunAsync(host, workspace, "message-owner");
        var secret = $"ingestion-message-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO ingestion_messages (run_id, at, workspace_id, level, text) VALUES (@run, now(), @workspace, 'info', @secret)",
            ("run", run), ("workspace", workspace.Value), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>A vector of the embedding cache of the workspace; its model key is the secret.</summary>
internal sealed class EmbeddingCacheEntrySeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Ingestion.Indexing.EmbeddingCacheEntry, PrismRag.Ingestion", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var secret = $"embedding-cache-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO embedding_cache (workspace_id, model_key, text_hash, vector, created_at) VALUES (@workspace, @secret, 'hash', '\\x00000000'::bytea, now())",
            ("workspace", workspace.Value), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>An answer of the enrichment cache of the workspace; its value is the secret.</summary>
internal sealed class EnrichmentCacheEntrySeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Ingestion.Pipeline.EnrichmentCacheEntry, PrismRag.Ingestion", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var secret = $"enrichment-cache-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO enrichment_cache (workspace_id, key, value, created_at) VALUES (@workspace, @key, @secret, now())",
            ("workspace", workspace.Value), ("key", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret)))), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>A maintenance operation of the search store started in the workspace; its request names the secret.</summary>
internal sealed class SearchOperationSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Ingestion.Maintenance.SearchOperation, PrismRag.Ingestion", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var secret = $"search-operation-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO search_operations (id, workspace_id, kind, request, created_at) VALUES (@id, @workspace, 'search.verify', jsonb_build_object('target', @secret::text), now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>The agents module's seeders: an agent through the routes, its versions as the table's owner.</summary>
internal static class AgentSeeds
{
    public static async Task<(string Id, string Name)> AgentAsync(Caller creator, WorkspaceId workspace, string sharing = "private")
    {
        var name = $"seeded-{IdFactory.System.NewGuid():N}";
        using var created = await creator.SendAsync(HttpMethod.Post, "/api/v1/agents", new { name, sharingScope = sharing }, workspace);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return ((await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(created)).GetProperty("id").GetString()!, name);
    }
}

/// <summary>An agent of the workspace (Agents), reached at <c>/api/v1/agents/{agentId}</c>; its name is the secret.</summary>
internal sealed class AgentSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Agents.Domain.Agent, PrismRag.Agents", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (id, name) = await AgentSeeds.AgentAsync(owner, workspace);
        return new IsolationSeed(name, "agentId", id);
    }
}

/// <summary>
/// A published version of an agent of the workspace (Agents); its notes are the secret. Publishing needs a draft whose
/// checklist is clean, which the node types of WP-6.5 make possible, so the version is written as the table's owner.
/// </summary>
internal sealed class AgentVersionSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Agents.Domain.AgentVersion, PrismRag.Agents", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (agent, _) = await AgentSeeds.AgentAsync(owner, workspace);
        var secret = $"agent-version-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO agent_versions (id, workspace_id, agent_id, number, notes, definition, definition_hash, published_by, published_at) "
            + "SELECT @id, workspace_id, id, 1, @secret, draft, draft_hash, owner_user_id, now() FROM agents WHERE id = @agent",
            ("id", IdFactory.System.NewGuid()), ("secret", secret), ("agent", AgentId.Parse(agent).Value));
        return new IsolationSeed(secret);
    }
}

/// <summary>A session of an agent of the workspace (Agents), its title the secret; made through the routes.</summary>
internal sealed class AgentSessionSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Agents.Domain.AgentSession, PrismRag.Agents", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (agent, _) = await AgentSeeds.AgentAsync(owner, workspace);
        var title = $"session-{IdFactory.System.NewGuid():N}";
        using var created = await owner.SendAsync(HttpMethod.Post, $"/api/v1/agents/{agent}/sessions", new { title }, workspace);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return new IsolationSeed(title);
    }
}

/// <summary>A message of a session of an agent of the workspace (Agents); its content is the secret, written as the table's owner.</summary>
internal sealed class SessionMessageSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Agents.Domain.SessionMessage, PrismRag.Agents", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (agent, _) = await AgentSeeds.AgentAsync(owner, workspace);
        using var created = await owner.SendAsync(HttpMethod.Post, $"/api/v1/agents/{agent}/sessions", new { title = "Seeded" }, workspace);
        var session = (await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(created)).GetProperty("id").GetGuid();
        var secret = $"session-message-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO session_messages (id, workspace_id, session_id, seq, role, content, attachments, created_at) VALUES (@id, @workspace, @session, 1, 'user', @secret, '{}'::uuid[], now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("session", session), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>A file given to an agent of the workspace (Agents); its name is the secret; uploaded through the routes.</summary>
internal sealed class AttachmentSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Agents.Domain.Attachment, PrismRag.Agents", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (agent, _) = await AgentSeeds.AgentAsync(owner, workspace);
        var name = $"attachment-{IdFactory.System.NewGuid():N}.txt";
        using var content = new StringContent("seeded", System.Text.Encoding.UTF8, "text/plain");
        using var uploaded = await owner.SendAsync(HttpMethod.Post, $"/api/v1/agents/{agent}/attachments?name={name}", content, workspace);
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return new IsolationSeed(name);
    }
}

/// <summary>A tool credential of the workspace (Agents); its name is the secret; reached at <c>/api/v1/tool-credentials/{credentialId}</c>.</summary>
internal sealed class ToolCredentialSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Agents.Domain.ToolCredential, PrismRag.Agents", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var name = $"credential-{IdFactory.System.NewGuid():N}"[..40];
        using var created = await owner.SendAsync(HttpMethod.Post, "/api/v1/tool-credentials", new { name, kind = "api-key", value = "seeded-value" }, workspace);
        var text = await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        created.StatusCode.Should().Be(HttpStatusCode.Created, text);
        return new IsolationSeed(name, "credentialId", System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("id").GetString());
    }
}

/// <summary>An MCP server of the workspace (Agents); its name is the secret; reached at <c>/api/v1/mcp-servers/{serverId}</c>.</summary>
internal sealed class McpServerSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Agents.Domain.McpServer, PrismRag.Agents", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        // A public address as a literal: registering checks the address without resolving a name or connecting.
        var name = $"mcp-{IdFactory.System.NewGuid():N}"[..36];
        using var created = await owner.SendAsync(HttpMethod.Post, "/api/v1/mcp-servers", new { name, transport = "http", url = "https://1.1.1.1/mcp" }, workspace);
        var text = await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        created.StatusCode.Should().Be(HttpStatusCode.Created, text);
        return new IsolationSeed(name, "serverId", System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("id").GetString());
    }
}

/// <summary>Pipelines for the security tests (Ingestion).</summary>
internal static class PipelineSeeds
{
    public static async Task<(string Id, string Name)> PipelineAsync(Caller creator, WorkspaceId workspace, string sharing = "private")
    {
        var name = $"seeded-{IdFactory.System.NewGuid():N}";
        using var created = await creator.SendAsync(HttpMethod.Post, "/api/v1/pipelines", new { name, sharingScope = sharing }, workspace);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return ((await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(created)).GetProperty("id").GetString()!, name);
    }
}

/// <summary>The compilation module's seeders: a template group through the routes, the rest as the tables' owner.</summary>
internal static class CompilationSeeds
{
    public static async Task<(string Id, string Name)> GroupAsync(Caller creator, WorkspaceId workspace)
    {
        var name = $"seeded-{IdFactory.System.NewGuid():N}";
        using var created = await creator.SendAsync(HttpMethod.Post, "/api/v1/compilation-template-groups", new { name, sharingScope = "workspace" }, workspace);
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return ((await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(created)).GetProperty("id").GetString()!, name);
    }

    /// <summary>Writes a row of a compilation table in the workspace, as the table's owner, and answers the secret it holds.</summary>
    public static async Task<string> RowAsync(SecurityHost host, WorkspaceId workspace, string stem, string sql)
    {
        var secret = $"{stem}-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(host, sql, ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("other", IdFactory.System.NewGuid()), ("secret", secret));
        return secret;
    }
}

/// <summary>A template group of the workspace (Compilation), shared with it, reached at <c>/api/v1/compilation-template-groups/{groupId}</c>; its name is the secret.</summary>
internal sealed class TemplateGroupSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Compilation.Domain.TemplateGroup, PrismRag.Compilation", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (id, name) = await CompilationSeeds.GroupAsync(owner, workspace);
        return new IsolationSeed(name, "groupId", id);
    }
}

/// <summary>A template of a group of the workspace (Compilation); its global rules are the secret.</summary>
internal sealed class TemplateSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Compilation.Domain.Template, PrismRag.Compilation", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (group, _) = await CompilationSeeds.GroupAsync(owner, workspace);
        var secret = $"template-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO compilation_templates (id, workspace_id, group_id, kind, global_rules) VALUES (@id, @workspace, @group, 'wiki', @secret)",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("group", Guid.Parse(group)), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>An artifact of a dataset of the workspace (Compilation); its title is the secret.</summary>
internal sealed class ArtifactSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Compilation.Domain.Artifact, PrismRag.Compilation", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace) =>
        new(await CompilationSeeds.RowAsync(host, workspace, "artifact",
            "INSERT INTO artifacts (id, workspace_id, dataset_id, kind, slug, title, body, sources, content_hash, is_manual, generation, updated_at) "
            + "VALUES (@id, @workspace, @other, 'wiki', 'page', @secret, '{}'::jsonb, '[]'::jsonb, 'hash', false, 1, now())"));
}

/// <summary>An edge between artifacts of the workspace (Compilation); its relation is the secret.</summary>
internal sealed class ArtifactEdgeSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Compilation.Domain.ArtifactEdge, PrismRag.Compilation", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace) =>
        new(await CompilationSeeds.RowAsync(host, workspace, "edge",
            "INSERT INTO artifact_edges (id, workspace_id, dataset_id, from_id, to_id, relation, weight, sources) "
            + "VALUES (@id, @workspace, @other, @other, @other, @secret, 1, '[]'::jsonb)"));
}

/// <summary>A change waiting to be compiled in the workspace (Compilation); its chat model is the secret.</summary>
internal sealed class CompileBacklogSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Compilation.Domain.CompileBacklogItem, PrismRag.Compilation", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace) =>
        new(await CompilationSeeds.RowAsync(host, workspace, "backlog",
            "INSERT INTO compile_backlog (id, workspace_id, dataset_id, kind, template_group_id, reason, chat_model, enqueued_at, available_at, attempts, again) "
            + "VALUES (@id, @workspace, @other, 'wiki', @other, 'manual', @secret, now() + interval '1 day', now() + interval '1 day', 0, false)"));
}

/// <summary>A compile run of the workspace (Compilation); its error is the secret.</summary>
internal sealed class CompileRunSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Compilation.Domain.CompileRun, PrismRag.Compilation", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace) =>
        new(await CompilationSeeds.RowAsync(host, workspace, "compile-run",
            "INSERT INTO compile_runs (id, workspace_id, dataset_id, kind, status, template_group_id, counters, error, started_at) "
            + "VALUES (@id, @workspace, @other, 'wiki', 'failed', @other, '{}'::jsonb, @secret, now())"));
}

/// <summary>A cached extraction of the workspace (Compilation); its value is the secret.</summary>
internal sealed class CompilationCacheSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Compilation.Domain.CompilationCacheEntry, PrismRag.Compilation", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace) =>
        new(await CompilationSeeds.RowAsync(host, workspace, "compilation-cache",
            "INSERT INTO compilation_cache (workspace_id, key, value, created_at) VALUES (@workspace, @other::text, @secret, now())"));
}

/// <summary>A search app of the workspace (Conversations), shared with it, reached at <c>/api/v1/search-apps/{searchAppId}</c>; its name is the secret.</summary>
internal sealed class SearchAppSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Conversations.Domain.SearchApp, PrismRag.Conversations", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (id, name) = await SearchAppSeeds.AppAsync(host, owner, workspace);
        return new IsolationSeed(name, "searchAppId", id.ToString());
    }
}

/// <summary>The search apps' seeder: an app shared with the workspace, as the table's owner.</summary>
internal static class SearchAppSeeds
{
    public static async Task<(Guid Id, string Name)> AppAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var id = IdFactory.System.NewGuid();
        var name = $"search-app-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO search_apps (id, workspace_id, owner_user_id, sharing_scope, name, dataset_ids, retrieval, temperature, features, is_public, created_at, updated_at) "
            + "VALUES (@id, @workspace, @owner, 1, @secret, '[]'::jsonb, '{}'::jsonb, 0.2, '{}'::jsonb, false, now(), now())",
            ("id", id), ("workspace", workspace.Value), ("owner", owner.User.Value), ("secret", name));
        return (id, name);
    }
}

/// <summary>The memory module's seeders: a memory shared with the workspace, and its rows, as the tables' owner.</summary>
internal static class MemorySeeds
{
    public static async Task<(Guid Id, string Name)> MemoryAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var id = IdFactory.System.NewGuid();
        var name = $"memory-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO memories (id, workspace_id, owner_user_id, sharing_scope, name, embedding_model, embedding_dimensions, types, size_limit_bytes, size_bytes, forgetting_policy, extraction, isolation, last_seq, locked, created_at, updated_at) "
            + "VALUES (@id, @workspace, @owner, 1, @secret, 'embed@main@scripted', 8, ARRAY['raw','semantic'], 5242880, 0, 'fifo', '{}'::jsonb, 'shared', 0, false, now(), now())",
            ("id", id), ("workspace", workspace.Value), ("owner", owner.User.Value), ("secret", name));
        return (id, name);
    }
}

/// <summary>A memory of the workspace (Memory), shared with it, reached at <c>/api/v1/memories/{memoryId}</c>; its name is the secret.</summary>
internal sealed class MemorySeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Memory.Domain.Memory, PrismRag.Memory", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (id, name) = await MemorySeeds.MemoryAsync(host, owner, workspace);
        return new IsolationSeed(name, "memoryId", id.ToString());
    }
}

/// <summary>A raw message of a memory of the workspace (Memory); its content is the secret.</summary>
internal sealed class MemoryMessageSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Memory.Domain.MemoryMessage, PrismRag.Memory", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (memory, _) = await MemorySeeds.MemoryAsync(host, owner, workspace);
        var secret = $"memory-message-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO memory_messages (id, workspace_id, memory_id, seq, role, content, at, size_bytes) VALUES (@id, @workspace, @memory, 1, 'user', @secret, now(), 40)",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("memory", memory), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>An item of a memory of the workspace (Memory); its content is the secret.</summary>
internal sealed class MemoryItemSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Memory.Domain.MemoryItem, PrismRag.Memory", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (memory, _) = await MemorySeeds.MemoryAsync(host, owner, workspace);
        var secret = $"memory-item-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO memory_items (id, workspace_id, memory_id, type, content, source_message_ids, at, size_bytes, created_at, updated_at) VALUES (@id, @workspace, @memory, 'semantic', @secret, '{}', now(), 40, now(), now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("memory", memory), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>An evaluation set of a dataset of the workspace (Retrieval); its name is the secret.</summary>
internal sealed class EvaluationSetSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Retrieval.Evaluation.EvaluationSet, PrismRag.Retrieval", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace) =>
        new((await EvaluationSeeds.SetAsync(host, workspace)).Secret);
}

/// <summary>A run of an evaluation set of the workspace (Retrieval); its question is the secret.</summary>
internal sealed class EvaluationRunSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Retrieval.Evaluation.EvaluationRun, PrismRag.Retrieval", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (set, _) = await EvaluationSeeds.SetAsync(host, workspace);
        var secret = $"evaluation-run-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO evaluation_runs (id, workspace_id, set_id, settings, metrics, cases, ran_at) VALUES (@id, @workspace, @set, '{}'::jsonb, '{}'::jsonb, jsonb_build_array(jsonb_build_object('question', @secret)), now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("set", set), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>A saved test query of the workspace (Retrieval); its question is the secret.</summary>
internal sealed class SavedQuerySeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Retrieval.Evaluation.SavedQuery, PrismRag.Retrieval", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var secret = $"saved-query-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO saved_queries (id, workspace_id, dataset_id, name, question, settings, created_at) VALUES (@id, @workspace, @dataset, 'Saved', @secret, '{}'::jsonb, now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("dataset", IdFactory.System.NewGuid()), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>The connectors module's seeders: a data source of the workspace, a link of it, and their rows, as the tables' owner.</summary>
internal static class ConnectorSeeds
{
    public static async Task<(Guid Id, string Name)> DataSourceAsync(SecurityHost host, WorkspaceId workspace)
    {
        var id = IdFactory.System.NewGuid();
        var name = $"data-source-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO data_sources (id, workspace_id, connector_id, name, settings, status, created_at, updated_at) VALUES (@id, @workspace, 'fake', @secret, '{}'::jsonb, 'active', now(), now())",
            ("id", id), ("workspace", workspace.Value), ("secret", name));
        return (id, name);
    }

    public static async Task<(Guid Id, string Secret)> LinkAsync(SecurityHost host, WorkspaceId workspace)
    {
        var (source, _) = await DataSourceAsync(host, workspace);
        var id = IdFactory.System.NewGuid();
        var secret = $"link-cursor-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO data_source_links (id, workspace_id, data_source_id, dataset_id, schedule, prune_schedule, auto_parse, allow_large_deletions, status, cursor, created_at, updated_at) "
            + "VALUES (@id, @workspace, @source, @dataset, '1d', '1d', true, false, 'active', @secret, now(), now())",
            ("id", id), ("workspace", workspace.Value), ("source", source), ("dataset", IdFactory.System.NewGuid()), ("secret", secret));
        return (id, secret);
    }
}

/// <summary>A data source of the workspace (Connectors), reached at <c>/api/v1/data-sources/{dataSourceId}</c>; its name is the secret.</summary>
internal sealed class DataSourceSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Connectors.Domain.DataSource, PrismRag.Connectors", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (id, name) = await ConnectorSeeds.DataSourceAsync(host, workspace);
        return new IsolationSeed(name, "dataSourceId", id.ToString());
    }
}

/// <summary>A link of a data source of the workspace to a dataset (Connectors); its cursor is the secret.</summary>
internal sealed class DataSourceLinkSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Connectors.Domain.Link, PrismRag.Connectors", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace) =>
        new((await ConnectorSeeds.LinkAsync(host, workspace)).Secret);
}

/// <summary>A sync run of a link of the workspace (Connectors); its error is the secret.</summary>
internal sealed class SyncRunSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Connectors.Domain.SyncRun, PrismRag.Connectors", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (link, _) = await ConnectorSeeds.LinkAsync(host, workspace);
        var secret = $"sync-run-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO sync_runs (id, workspace_id, link_id, kind, status, counters, error, started_at) VALUES (@id, @workspace, @link, 'sync', 'failed', '{}'::jsonb, @secret, now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("link", link), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>An item a link of the workspace brought in (Connectors); its external id is the secret.</summary>
internal sealed class SourceItemSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Connectors.Domain.SourceItemRecord, PrismRag.Connectors", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (link, _) = await ConnectorSeeds.LinkAsync(host, workspace);
        var secret = $"source-item-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO source_items (id, workspace_id, link_id, external_id, document_id, permissions, updated_at) VALUES (@id, @workspace, @link, @secret, @document, '[]'::jsonb, now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("link", link), ("secret", secret), ("document", IdFactory.System.NewGuid()));
        return new IsolationSeed(secret);
    }
}

/// <summary>The channels module's seeders: a channel of the workspace and a conversation of it, as the tables' owner.</summary>
internal static class ChannelSeeds
{
    public static async Task<(Guid Id, string Name)> ChannelAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var id = IdFactory.System.NewGuid();
        var name = $"channel-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO channels (id, workspace_id, owner_id, plugin_id, name, target_kind, target_id, settings, enabled, group_mode, runtime, created_at, updated_at) "
            + "VALUES (@id, @workspace, @owner, 'fake', @secret, 'assistant', 'ast_x', '{}'::jsonb, false, 'mention', '{\"state\":\"idle\",\"updatedAt\":\"2026-12-04T00:00:00Z\"}'::jsonb, now(), now())",
            ("id", id), ("workspace", workspace.Value), ("owner", owner.User.Value), ("secret", name));
        return (id, name);
    }
}

/// <summary>A channel of the workspace (Channels), reached at <c>/api/v1/channels/{channelId}</c>; its name is the secret.</summary>
internal sealed class ChannelSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Channels.Domain.Channel, PrismRag.Channels", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (id, name) = await ChannelSeeds.ChannelAsync(host, owner, workspace);
        return new IsolationSeed(name, "channelId", id.ToString());
    }
}

/// <summary>A platform conversation of a channel of the workspace (Channels); its key is the secret.</summary>
internal sealed class ChannelConversationSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Channels.Domain.ChannelConversation, PrismRag.Channels", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (channel, _) = await ChannelSeeds.ChannelAsync(host, owner, workspace);
        var secret = $"channel-conversation-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO channel_conversations (id, workspace_id, channel_id, conversation_key, created_at, last_message_at) VALUES (@id, @workspace, @channel, @secret, now(), now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("channel", channel), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

internal static class EvaluationSeeds
{
    public static async Task<(Guid Set, string Secret)> SetAsync(SecurityHost host, WorkspaceId workspace)
    {
        var set = IdFactory.System.NewGuid();
        var secret = $"evaluation-set-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO evaluation_sets (id, workspace_id, dataset_id, name, cases, created_at, updated_at) VALUES (@id, @workspace, @dataset, @secret, '[]'::jsonb, now(), now())",
            ("id", set), ("workspace", workspace.Value), ("dataset", IdFactory.System.NewGuid()), ("secret", secret));
        return (set, secret);
    }
}

/// <summary>A pipeline of the workspace (Ingestion), reached at <c>/api/v1/pipelines/{pipelineId}</c>; its name is the secret.</summary>
internal sealed class PipelineSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Ingestion.Domain.IngestionPipeline, PrismRag.Ingestion", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (id, name) = await PipelineSeeds.PipelineAsync(owner, workspace);
        return new IsolationSeed(name, "pipelineId", id);
    }
}

/// <summary>A published version of a pipeline of the workspace (Ingestion); its notes are the secret.</summary>
internal sealed class PipelineVersionSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Ingestion.Domain.IngestionPipelineVersion, PrismRag.Ingestion", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (pipeline, _) = await PipelineSeeds.PipelineAsync(owner, workspace);
        var notes = $"notes-{IdFactory.System.NewGuid():N}";
        using var published = await owner.SendAsync(HttpMethod.Post, $"/api/v1/pipelines/{pipeline}:publish", new { notes }, workspace);
        published.StatusCode.Should().Be(HttpStatusCode.Created, await published.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return new IsolationSeed(notes);
    }
}

/// <summary>A webhook of an agent of the workspace (Agents); the name of its token header is the secret.</summary>
internal sealed class AgentWebhookSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Agents.Domain.AgentWebhook, PrismRag.Agents", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (agent, _) = await AgentSeeds.AgentAsync(owner, workspace);
        var header = $"X-Iso-{IdFactory.System.NewGuid():N}";
        using var created = await owner.SendAsync(HttpMethod.Post, $"/api/v1/agents/{agent}/webhooks", new { security = "token", header }, workspace);
        var text = await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        created.StatusCode.Should().Be(HttpStatusCode.Created, text);
        return new IsolationSeed(header);
    }
}

/// <summary>A logged call of a webhook of the workspace (Agents); its source is the secret, written as the table's owner.</summary>
internal sealed class WebhookCallSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Agents.Domain.WebhookCall, PrismRag.Agents", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var secret = $"call-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO webhook_calls (at, workspace_id, webhook_id, method, source, status, outcome, latency_ms) VALUES (now(), @workspace, gen_random_uuid(), 'POST', @secret, 202, 'accepted', 1)",
            ("workspace", workspace.Value), ("secret", secret));
        return new IsolationSeed(secret);
    }
}

/// <summary>A skill space of the workspace (Agents, FR-TOOL-030), over a folder with one skill, reached at <c>/api/v1/skill-spaces/{skillSpaceId}</c>.</summary>
internal sealed class SkillSpaceSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Agents.Domain.SkillSpace, PrismRag.Agents", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (id, name, _) = await SkillSeeds.SpaceAsync(owner, workspace);
        return new IsolationSeed(name, "skillSpaceId", id);
    }
}

/// <summary>A skill a skill space's indexing found (Agents, FR-TOOL-030); its description is the secret.</summary>
internal sealed class IndexedSkillSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Agents.Domain.IndexedSkill, PrismRag.Agents", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (_, _, description) = await SkillSeeds.SpaceAsync(owner, workspace);
        return new IsolationSeed(description);
    }
}

/// <summary>Skill spaces the suites make: a folder of the file manager with one skill, and a space over it.</summary>
internal static class SkillSeeds
{
    public static async Task<(string Id, string Name, string Description)> SpaceAsync(Caller owner, WorkspaceId workspace)
    {
        var marker = IdFactory.System.NewGuid().ToString("N");
        using var folder = await owner.SendAsync(HttpMethod.Post, "/api/v1/folders", new { name = $"skills-{marker}" }, workspace);
        folder.StatusCode.Should().Be(HttpStatusCode.Created, await folder.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var folderId = (await SecurityHost.ReadAsync<System.Text.Json.JsonElement>(folder)).GetProperty("id").GetString()!;
        var description = $"Skill description {marker}";
        using var body = new MultipartFormDataContent();
        body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes($"---\nname: skill-{marker[..8]}\ndescription: {description}\n---\nSteps.\n")), "files", "skill/SKILL.md");
        using var uploaded = await owner.SendAsync(HttpMethod.Post, $"/api/v1/files?folderId={folderId}", body, workspace);
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var name = $"skill-space-{marker}";
        using var created = await owner.SendAsync(HttpMethod.Post, "/api/v1/skill-spaces", new { name, folderId }, workspace);
        var text = await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        created.StatusCode.Should().Be(HttpStatusCode.Created, text);
        var space = System.Text.Json.JsonDocument.Parse(text).RootElement;
        space.GetProperty("skillCount").GetInt32().Should().Be(1, text);
        return (space.GetProperty("id").GetString()!, name, description);
    }
}

/// <summary>A schedule of an agent of the workspace (Agents); its question is the secret, written as the table's owner.</summary>
internal sealed class AgentScheduleSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Agents.Domain.AgentSchedule, PrismRag.Agents", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var (agent, _) = await AgentSeeds.AgentAsync(owner, workspace);
        var secret = $"schedule-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO agent_schedules (id, workspace_id, agent_id, cron, time_zone, query, missed_run_policy, enabled, created_by, created_at, updated_at) "
            + "SELECT @id, workspace_id, id, '0 9 * * *', 'UTC', @secret, 'skip', false, owner_user_id, now(), now() FROM agents WHERE id = @agent",
            ("id", IdFactory.System.NewGuid()), ("secret", secret), ("agent", AgentId.Parse(agent).Value));
        return new IsolationSeed(secret);
    }
}

/// <summary>An outbound webhook subscription of the workspace (Platform); its name is the secret, written as the table's owner.</summary>
internal sealed class WebhookSubscriptionSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Platform.Domain.WebhookSubscription, PrismRag.Platform", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var secret = $"subscription-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO webhook_subscriptions (id, workspace_id, name, url, events, secret_ref, enabled, created_by, created_at, updated_at) "
            + "VALUES (@id, @workspace, @secret, 'https://receiver.example/hook', ARRAY['document.parsed'], 'seeded', false, @owner, now(), now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("secret", secret), ("owner", owner.User.Value));
        return new IsolationSeed(secret);
    }
}

/// <summary>A delivery of an outbound webhook of the workspace (Platform); its event id is the secret, written as the table's owner.</summary>
internal sealed class WebhookDeliverySeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Platform.Domain.WebhookDelivery, PrismRag.Platform", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var secret = $"delivery-{IdFactory.System.NewGuid():N}";
        await RunSeeds.ExecuteAsync(
            host,
            "WITH made AS (INSERT INTO webhook_subscriptions (id, workspace_id, name, url, events, secret_ref, enabled, created_by, created_at, updated_at) "
            + "VALUES (gen_random_uuid(), @workspace, 'Seeded', 'https://receiver.example/hook', ARRAY['document.parsed'], 'seeded', false, @owner, now(), now()) RETURNING id) "
            + "INSERT INTO webhook_deliveries (id, workspace_id, subscription_id, event_id, event_type, body, status, attempts, created_at, retry_until) "
            + "SELECT gen_random_uuid(), @workspace, id, @secret, 'document.parsed', '{}'::jsonb, 'failed', 1, now(), now() FROM made",
            ("workspace", workspace.Value), ("secret", secret), ("owner", owner.User.Value));
        return new IsolationSeed(secret);
    }
}

/// <summary>A quota limit of the workspace (Platform); a hard limit no other workspace has is the secret, written as the table's owner.</summary>
internal sealed class QuotaLimitSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Platform.Domain.QuotaLimit, PrismRag.Platform", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var limit = 7_100_000_000_000 + (IdFactory.System.NewGuid().GetHashCode() & 0x3FFFFFFF);
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO quotas (workspace_id, kind, soft_limit, hard_limit, updated_at) VALUES (@workspace, 'Documents', NULL, @limit, now()) "
            + "ON CONFLICT (workspace_id, kind) DO UPDATE SET hard_limit = EXCLUDED.hard_limit",
            ("workspace", workspace.Value), ("limit", limit));
        return new IsolationSeed(limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}

/// <summary>A quota counter of the workspace (Platform); a month's use no other workspace has is the secret, written as the table's owner.</summary>
internal sealed class QuotaCounterSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Platform.Domain.QuotaCounter, PrismRag.Platform", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var used = 7_200_000_000_000 + (IdFactory.System.NewGuid().GetHashCode() & 0x3FFFFFFF);
        // The suite's own completions may have counted tokens this month already: the seeded use replaces them.
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO quota_usage (workspace_id, kind, period_start, used, updated_at) VALUES (@workspace, 'TokensPerMonth', date_trunc('month', now())::date, @used, now()) "
            + "ON CONFLICT (workspace_id, kind, period_start) DO UPDATE SET used = EXCLUDED.used",
            ("workspace", workspace.Value), ("used", used));
        return new IsolationSeed(used.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}

/// <summary>An upload a content scanner flagged in the workspace (Knowledge, FR-FILE-008); its file name is the secret, written as the table's owner.</summary>
internal sealed class QuarantinedUploadSeeder : IIsolationSeeder
{
    public Type EntityType { get; } = Type.GetType("PrismRag.Knowledge.Domain.QuarantinedUpload, PrismRag.Knowledge", throwOnError: true)!;

    public async Task<IsolationSeed> SeedAsync(SecurityHost host, Caller owner, WorkspaceId workspace)
    {
        var secret = $"quarantined-{IdFactory.System.NewGuid():N}.pdf";
        await RunSeeds.ExecuteAsync(
            host,
            "INSERT INTO quarantined_uploads (id, workspace_id, file_name, media_type, sha256, size_bytes, threat, scanner, source, uploaded_by, storage_key, quarantined_at) "
            + "VALUES (@id, @workspace, @secret, 'application/pdf', repeat('a', 64), 1, 'Seeded.Threat', 'seeded', 'upload', @owner, 'ws/seeded/quarantine/seeded', now())",
            ("id", IdFactory.System.NewGuid()), ("workspace", workspace.Value), ("secret", secret), ("owner", owner.User.Value));
        return new IsolationSeed(secret);
    }
}

/// <summary>The rules of the isolation suite.</summary>
internal static class IsolationSuite
{
    /// <summary>The seeders there are. A module that adds a workspace-owned entity adds its seeder here.</summary>
    public static IReadOnlyList<IIsolationSeeder> Seeders { get; } = [new OperationSeeder(), new WorkspaceSettingSeeder(), new ProviderInstanceSeeder(), new InstanceModelSeeder(), new DefaultModelSeeder(), new ModelGroupSeeder(), new UsageEventSeeder(), new UsageDailySeeder(), new DatasetSeeder(), new DocumentSeeder(), new BlobSeeder(), new DocumentGenerationSeeder(), new DatasetRowSeeder(), new ChunkOverrideSeeder(), new FolderSeeder(), new StoredFileSeeder(), new UploadSessionSeeder(), new RunSeeder(), new RunEventSeeder(), new PendingRequestSeeder(), new RunEffectSeeder(), new WorkflowCheckpointSeeder(), new IngestionRunSeeder(), new StageRunSeeder(), new IngestionMessageSeeder(), new EmbeddingCacheEntrySeeder(), new EnrichmentCacheEntrySeeder(), new SearchOperationSeeder(), new AssistantSeeder(), new ConversationSeeder(), new MessageSeeder(), new AgentSeeder(), new AgentVersionSeeder(), new AgentSessionSeeder(), new SessionMessageSeeder(), new AttachmentSeeder(), new ToolCredentialSeeder(), new McpServerSeeder(), new AgentWebhookSeeder(), new WebhookCallSeeder(), new PipelineSeeder(), new PipelineVersionSeeder(), new ChatAttachmentSeeder(), new TemplateGroupSeeder(), new TemplateSeeder(), new ArtifactSeeder(), new ArtifactEdgeSeeder(), new CompileBacklogSeeder(), new CompileRunSeeder(), new CompilationCacheSeeder(), new MemorySeeder(), new MemoryMessageSeeder(), new MemoryItemSeeder(), new SearchAppSeeder(), new EvaluationSetSeeder(), new EvaluationRunSeeder(), new SavedQuerySeeder(), new DataSourceSeeder(), new DataSourceLinkSeeder(), new SyncRunSeeder(), new SourceItemSeeder(), new ChannelSeeder(), new ChannelConversationSeeder(), new AgentScheduleSeeder(), new SkillSpaceSeeder(), new IndexedSkillSeeder(), new WebhookSubscriptionSeeder(), new WebhookDeliverySeeder(), new QuotaLimitSeeder(), new QuotaCounterSeeder(), new QuarantinedUploadSeeder(), new ResourceGrantSeeder()];

    /// <summary>The product's assemblies: every PrismRag assembly beside the tests that is not a test, a fixture or the test kit.</summary>
    public static IReadOnlyList<Assembly> ProductAssemblies() =>
        [.. Directory.GetFiles(AppContext.BaseDirectory, "PrismRag.*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => name is not null && !name.EndsWith(".Tests", StringComparison.Ordinal) && !name.StartsWith("PrismRag.Testing", StringComparison.Ordinal)
                && !name.StartsWith("PrismRag.Fixtures", StringComparison.Ordinal) && name != "PrismRag.Conformance")
            .Select(name => Assembly.Load(name!))];

    /// <summary>The workspace-owned entity types without a seeder: each one fails the suite.</summary>
    public static IReadOnlyList<string> Unseeded(IEnumerable<Assembly> assemblies, IEnumerable<IIsolationSeeder> seeders)
    {
        var seeded = seeders.Select(seeder => seeder.EntityType).ToHashSet();
        return
        [
            .. assemblies.SelectMany(Loadable)
                .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IWorkspaceOwned).IsAssignableFrom(type) && !seeded.Contains(type))
                .Select(type => $"{type.FullName} is owned by a workspace and has no isolation seeder.")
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
/// The isolation suite (design document 07, threat T1): every route that names a workspace, called by a member of
/// workspace A with workspace B's ids, answers 404 or 403 and nothing of B.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed partial class IsolationSuiteTests(PostgresFixture server) : IAsyncLifetime
{
    private SecurityHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await SecurityHost.StartAsync(server);

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Routes_naming_a_workspace__called_with_another_workspaces_ids__answer_nothing_of_it()
    {
        var alice = await _host.SignUpAsync("alice");
        var bob = await _host.SignUpAsync("bob");
        var bobsMember = await _host.SignUpAsync("bobs-member");
        await SecurityHost.TeamAsync(alice, "Alpha");
        var secretName = $"Bravo-{IdFactory.System.NewGuid():N}";
        var bravo = await SecurityHost.TeamAsync(bob, secretName, (bobsMember, "editor"));
        var invitation = await SecurityHost.PendingInvitationAsync(bob, bravo);
        var secrets = new List<string> { secretName, bob.Email, bobsMember.Email };
        var ids = new Dictionary<string, string>(StringComparer.Ordinal) { ["workspaceId"] = bravo.ToString(), ["userId"] = bobsMember.User.ToString(), ["invitationId"] = invitation.ToString() };
        foreach (var seeder in IsolationSuite.Seeders)
        {
            var seed = await seeder.SeedAsync(_host, bob, bravo);
            secrets.Add(seed.Secret);
            if (seed.RouteValue is { } name)
            {
                ids[name] = seed.Id!;
            }
        }

        var failures = new List<string>();
        // Every route that names a workspace, or a resource a seeder made in B.
        var routes = _host.Routes.Where(route => RouteValue().Matches(route.Pattern).Any(match => match.Groups["name"].Value == "workspaceId" || (ids.ContainsKey(match.Groups["name"].Value) && match.Groups["name"].Value is not ("userId" or "invitationId")))).ToList();
        routes.Should().NotBeEmpty();

        // Alice asks with her session, and with a key of her own workspace that holds every scope (WP-9.10): a key is
        // bound to its workspace, and no route reaches past it.
        var alphaKey = await _host.KeyAsync(alice, await SecurityHost.PersonalWorkspaceOfAsync(alice, "Alpha"), "datasets:read", "datasets:write", "chat:use", "agents:run", "admin");
        foreach (var caller in new[] { alice, alphaKey })
        {
            foreach (var route in routes)
            {
                foreach (var method in route.Methods)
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

        // The key names B in the header, on every route that acts in the workspace of the request: refused, and nothing of B.
        foreach (var route in _host.Routes.Where(route => route.Methods.Contains("GET") && !route.Pattern.Contains('{', StringComparison.Ordinal) && route.Pattern.StartsWith("/api/v1/", StringComparison.Ordinal) && route.Security is PermissionEndpoint))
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
        (await SecurityHost.ReadAsync<List<Identity.Contracts.WorkspaceResponse>>(await bob.SendAsync(HttpMethod.Get, "/api/v1/workspaces"))).Should().Contain(workspace => workspace.Id == bravo, "the calls changed nothing of B");
    }

    [Fact]
    public void Every_workspace_owned_entity__has_an_isolation_seeder() =>
        IsolationSuite.Unseeded(IsolationSuite.ProductAssemblies(), IsolationSuite.Seeders).Should().BeEmpty();

    [Fact]
    public void Rule__finds_a_workspace_owned_entity_without_a_seeder()
    {
        var unseeded = IsolationSuite.Unseeded([typeof(IsolationSuiteTests).Assembly], IsolationSuite.Seeders);

        unseeded.Should().ContainSingle().Which.Should().Contain(nameof(Forgotten));
        IsolationSuite.ProductAssemblies().Select(assembly => assembly.GetName().Name).Should().Contain(["PrismRag.Identity", "PrismRag.Infrastructure"]).And.NotContain("PrismRag.Security.Tests");
    }

    /// <summary>A workspace-owned entity nobody seeds: the rule must find it.</summary>
    internal sealed class Forgotten : IWorkspaceOwned
    {
        public WorkspaceId WorkspaceId { get; init; }
    }

    [GeneratedRegex(@"\{\*{0,2}(?<name>\w+)(:[^}]*)?\}")]
    private static partial Regex RouteValue();
}
