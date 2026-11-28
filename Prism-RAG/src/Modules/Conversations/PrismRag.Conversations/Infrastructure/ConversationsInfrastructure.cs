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
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Infrastructure;

/// <summary>The persistence module of the conversations: its history table is <c>__migrations_conversations</c>.</summary>
internal sealed class ConversationsPersistence : IPersistenceModule
{
    public static string Name => "conversations";
}

/// <summary>The conversation tables of design document 02, section 4.6: <c>assistants</c> (WP-4.6), and conversations and messages with WP-4.7.</summary>
internal sealed class ConversationsDbContext(DbContextOptions<ConversationsDbContext> options) : ModuleDbContext<ConversationsPersistence>(options)
{
    public DbSet<Assistant> Assistants => Set<Assistant>();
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

    public static PropertyBuilder<T> AsJson<T>(this PropertyBuilder<T> property)
        where T : class =>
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

        // An assistant is private to its creator (FR-ID-023): every list is the creator's, the newest first.
        builder.HasIndex(assistant => new { assistant.WorkspaceId, assistant.OwnerUserId, assistant.CreatedAt }).HasFilter("deleted_at IS NULL");
    }
}

/// <summary>Finds the assistant a route names in <c>{assistantId}</c>, in the workspace the request acts in, for the permission filter: private to its creator.</summary>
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
