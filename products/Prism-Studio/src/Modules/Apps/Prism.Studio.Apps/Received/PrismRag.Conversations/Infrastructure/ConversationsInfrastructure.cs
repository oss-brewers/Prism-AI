using PrismRag.Abstractions.Access;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Domain;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Infrastructure;

/// <summary>The persistence module of the conversations: its history table is <c>__migrations_conversations</c>.</summary>
internal sealed class ConversationsPersistence : IPersistenceModule
{
    public static string Name => "conversations";
}

/// <summary>The conversation tables of design document 02, section 4.6: <c>assistants</c> (WP-4.6), <c>conversations</c> and <c>messages</c> (WP-4.7).</summary>
internal sealed class ConversationsDbContext(DbContextOptions<ConversationsDbContext> options) : ModuleDbContext<ConversationsPersistence>(options)
{
    public DbSet<Assistant> Assistants => Set<Assistant>();

    public DbSet<Conversation> Conversations => Set<Conversation>();

    public DbSet<Message> Messages => Set<Message>();

    public DbSet<ChatAttachment> Attachments => Set<ChatAttachment>();

    public DbSet<SearchApp> SearchApps => Set<SearchApp>();

    // The sources of an answer are kept as JSON with it; the convention that finds them through the message's list of
    // them would otherwise take them for an entity.
    protected override void ConfigureModule(ModelBuilder modelBuilder) => modelBuilder.Ignore<SourceRef>();
}

/// <summary>The assistants that are not deleted.</summary>
internal static class LiveAssistants
{
    public static IQueryable<Assistant> Live(this IQueryable<Assistant> assistants) => assistants.Where(assistant => assistant.DeletedAt == null);
}

/// <summary>A value kept as JSON in a <c>jsonb</c> column, compared by its JSON so that a change inside it is saved.</summary>
internal static class JsonColumn
{
    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web);

    // A null value is stored as SQL null: EF Core does not pass it through the converter.
    public static PropertyBuilder<T> AsJson<T>(this PropertyBuilder<T> property)
        where T : class? =>
        property.HasColumnType("jsonb")
            .HasConversion(
                value => JsonSerializer.Serialize(value, _options),
                text => JsonSerializer.Deserialize<T>(text, _options)!,
                new ValueComparer<T>(
                    (left, right) => JsonSerializer.Serialize(left, _options) == JsonSerializer.Serialize(right, _options),
                    value => JsonSerializer.Serialize(value, _options).GetHashCode(StringComparison.Ordinal),
                    value => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, _options), _options)!));
}

[EntityConfigurationFor(typeof(ConversationsDbContext))]
internal sealed class AssistantConfiguration : IEntityTypeConfiguration<Assistant>
{
    public void Configure(EntityTypeBuilder<Assistant> builder)
    {
        builder.ToTable("assistants");
        builder.HasKey(assistant => assistant.Id);
        builder.Property(assistant => assistant.Id).ValueGeneratedNever();
        builder.Ignore(assistant => assistant.DomainEvents);
        builder.Ignore(assistant => assistant.Warnings);
        builder.Property(assistant => assistant.Name).HasMaxLength(Assistant.MaximumNameLength);
        builder.Property(assistant => assistant.Description).HasMaxLength(Assistant.MaximumDescriptionLength);
        builder.Property(assistant => assistant.ChatModel).HasMaxLength(500);
        builder.Property(assistant => assistant.Generation).AsJson();
        builder.Property(assistant => assistant.Datasets).AsJson().HasColumnName("dataset_ids");
        builder.Property(assistant => assistant.Variables).AsJson();
        builder.Property(assistant => assistant.Retrieval).AsJson();
        builder.Property(assistant => assistant.Features).AsJson();
        builder.Property(assistant => assistant.Agentic).AsJson();
        builder.Property(assistant => assistant.WebSearch).AsJson();
        builder.Property(assistant => assistant.AgenticTemplate).HasMaxLength(PrismRag.AI.Agents.AgenticTemplate.MaximumLength);
        builder.Property(assistant => assistant.AvatarBlob).HasMaxLength(1024);

        // An assistant is private to its creator (FR-ID-023): every list is the creator's, the newest first.
        builder.HasIndex(assistant => new { assistant.WorkspaceId, assistant.OwnerUserId, assistant.CreatedAt }).HasFilter("deleted_at IS NULL");
    }
}

[EntityConfigurationFor(typeof(ConversationsDbContext))]
internal sealed class ConversationConfiguration : IEntityTypeConfiguration<Conversation>
{
    public void Configure(EntityTypeBuilder<Conversation> builder)
    {
        builder.ToTable("conversations");
        builder.HasKey(conversation => conversation.Id);
        builder.Property(conversation => conversation.Id).ValueGeneratedNever();
        builder.Ignore(conversation => conversation.DomainEvents);
        builder.Ignore(conversation => conversation.HasFirstExchange);
        builder.Property(conversation => conversation.Title).HasMaxLength(Conversation.MaximumTitleLength);
        builder.Property(conversation => conversation.SessionState).AsJson();
        builder.Property(conversation => conversation.ExternalUser).HasMaxLength(Conversation.MaximumExternalUserLength);
        builder.HasMany(conversation => conversation.Messages).WithOne().HasForeignKey(message => message.ConversationId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(conversation => conversation.Messages).HasField("_messages").UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.HasOne<Assistant>().WithMany().HasForeignKey(conversation => conversation.AssistantId).OnDelete(DeleteBehavior.Cascade);

        // A user's conversations with an assistant, the most recent first (FR-CHAT-014).
        builder.HasIndex(conversation => new { conversation.AssistantId, conversation.OwnerUserId, conversation.LastMessageAt });
    }
}

/// <summary>The table <c>chat_attachments</c> (FR-CHAT-013).</summary>
[EntityConfigurationFor(typeof(ConversationsDbContext))]
internal sealed class ChatAttachmentConfiguration : IEntityTypeConfiguration<ChatAttachment>
{
    public void Configure(EntityTypeBuilder<ChatAttachment> builder)
    {
        builder.ToTable("chat_attachments");
        builder.HasKey(attachment => attachment.Id);
        builder.Property(attachment => attachment.Id).ValueGeneratedNever();
        builder.Ignore(attachment => attachment.IsImage);
        builder.Property(attachment => attachment.Name).HasMaxLength(ChatAttachment.MaximumNameLength);
        builder.Property(attachment => attachment.MediaType).HasMaxLength(200);
        builder.Property(attachment => attachment.BlobKey).HasMaxLength(1024);
        builder.Property(attachment => attachment.ExternalUser).HasMaxLength(Conversation.MaximumExternalUserLength);
        builder.HasOne<Assistant>().WithMany().HasForeignKey(attachment => attachment.AssistantId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(attachment => new { attachment.AssistantId, attachment.CreatedBy });
    }
}

[EntityConfigurationFor(typeof(ConversationsDbContext))]
internal sealed class MessageConfiguration : IEntityTypeConfiguration<Message>
{
    public void Configure(EntityTypeBuilder<Message> builder)
    {
        builder.ToTable("messages");
        builder.HasKey(message => message.Id);
        builder.Property(message => message.Id).ValueGeneratedNever();
        builder.Property(message => message.Role).HasMaxLength(20);
        builder.Property(message => message.Mode).HasMaxLength(20);
        builder.Property(message => message.FinishReason).HasMaxLength(40);
        builder.Property(message => message.Usage).AsJson();
        builder.Property(message => message.Citations).AsJson();
        builder.Property(message => message.References).AsJson();
        builder.Property(message => message.Feedback).AsJson();
        builder.HasIndex(message => new { message.ConversationId, message.Seq }).IsUnique();
    }
}
/// <summary>Finds the assistant a route names in <c>{assistantId}</c>, in the workspace the request acts in, for the permission filter: private to its creator.</summary>
/// <summary>The datasets of an assistant an embed token opens (WP-5.5): its own, none when it is deleted or does not exist.</summary>
internal sealed class AssistantEmbedDatasets(ConversationsDbContext context) : IEmbedResourceDatasets
{
    public string ResourceKind => ConversationsResources.Assistant;

    public async Task<IReadOnlyList<DatasetId>> DatasetsAsync(string resourceId, CancellationToken cancellationToken)
    {
        if (!AssistantId.TryParse(resourceId, out var id))
        {
            return [];
        }

        var datasets = await context.Assistants.Live().Where(assistant => assistant.Id == id).Select(assistant => assistant.Datasets).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return datasets ?? [];
    }
}

internal sealed class AssistantRefResolver(ConversationsDbContext context) : IResourceRefResolver
{
    string IResourceRefResolver.Kind => ConversationsResources.Assistant;

    public async ValueTask<ResourceRef?> ResolveAsync(HttpContext httpContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (!AssistantId.TryParse(httpContext.Request.RouteValues[ConversationsResources.AssistantRouteValue]?.ToString(), out var id))
        {
            return null;
        }

        var found = await context.Assistants.Live().Where(assistant => assistant.Id == id)
            .Select(assistant => new { assistant.WorkspaceId, assistant.OwnerUserId })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return found is null ? null : new ResourceRef(found.WorkspaceId, ConversationsResources.Assistant, id.ToString(), found.OwnerUserId, SharingScope.Private);
    }
}

[EntityConfigurationFor(typeof(ConversationsDbContext))]
internal sealed class SearchAppConfiguration : IEntityTypeConfiguration<SearchApp>
{
    public void Configure(EntityTypeBuilder<SearchApp> builder)
    {
        builder.ToTable("search_apps");
        builder.HasKey(app => app.Id);
        builder.Property(app => app.Id).ValueGeneratedNever();
        builder.Ignore(app => app.DomainEvents);
        builder.Property(app => app.Name).HasMaxLength(SearchApp.MaximumNameLength);
        builder.Property(app => app.Description).HasMaxLength(SearchApp.MaximumDescriptionLength);
        builder.Property(app => app.Datasets).AsJson().HasColumnName("dataset_ids");
        builder.Property(app => app.Retrieval).AsJson();
        builder.Property(app => app.ChatModel).HasMaxLength(500);
        builder.Property(app => app.Features).AsJson();
        builder.HasIndex(app => new { app.WorkspaceId, app.Name });
    }
}

/// <summary>Finds the search app a route names, for the permission filter.</summary>
internal sealed class SearchAppRefResolver(ConversationsDbContext context) : IResourceRefResolver
{
    string IResourceRefResolver.Kind => SearchAppResources.SearchApp;

    public async ValueTask<ResourceRef?> ResolveAsync(HttpContext httpContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (!Guid.TryParse(httpContext.Request.RouteValues[SearchAppResources.RouteValue]?.ToString(), out var id))
        {
            return null;
        }

        var found = await context.SearchApps.Where(app => app.Id == id)
            .Select(app => new { app.WorkspaceId, app.OwnerUserId, app.SharingScope })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return found is null ? null : new ResourceRef(found.WorkspaceId, SearchAppResources.SearchApp, id.ToString(), found.OwnerUserId, found.SharingScope);
    }
}

/// <summary>The datasets a search app's embed tokens give its visitors to search.</summary>
internal sealed class SearchAppEmbedDatasets(ConversationsDbContext context) : IEmbedResourceDatasets
{
    public string ResourceKind => SearchAppResources.SearchApp;

    public async Task<IReadOnlyList<DatasetId>> DatasetsAsync(string resourceId, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(resourceId, out var id))
        {
            return [];
        }

        var datasets = await context.SearchApps.Where(app => app.Id == id).Select(app => app.Datasets).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return datasets ?? [];
    }
}
