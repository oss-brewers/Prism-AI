using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Memory.Contracts;
using PrismRag.Memory.Domain;
using MemoryAggregate = PrismRag.Memory.Domain.Memory;

namespace PrismRag.Memory.Infrastructure;

/// <summary>The persistence module of memory: its history table is <c>__migrations_memory</c>.</summary>
internal sealed class MemoryPersistence : IPersistenceModule
{
    public static string Name => "memory";
}

/// <summary>The memory tables of design document 02, section 4.9 (WP-7.8).</summary>
internal sealed class MemoryDbContext(DbContextOptions<MemoryDbContext> options) : ModuleDbContext<MemoryPersistence>(options)
{
    public DbSet<MemoryAggregate> Memories => Set<MemoryAggregate>();

    public DbSet<MemoryMessage> Messages => Set<MemoryMessage>();

    public DbSet<MemoryItem> Items => Set<MemoryItem>();
}

[EntityConfigurationFor(typeof(MemoryDbContext))]
internal sealed class MemoryConfiguration : IEntityTypeConfiguration<MemoryAggregate>
{
    public void Configure(EntityTypeBuilder<MemoryAggregate> builder)
    {
        builder.ToTable("memories");
        builder.HasKey(memory => memory.Id);
        builder.Property(memory => memory.Id).ValueGeneratedNever();
        builder.Ignore(memory => memory.DomainEvents);
        builder.Ignore(memory => memory.ExtractedTypes);
        builder.Ignore(memory => memory.Excess);
        builder.Property(memory => memory.Name).HasMaxLength(MemoryAggregate.MaximumNameLength);
        builder.Property(memory => memory.Description).HasMaxLength(MemoryAggregate.MaximumDescriptionLength);
        builder.Property(memory => memory.EmbeddingModel).HasMaxLength(500);
        builder.Property(memory => memory.ChatModel).HasMaxLength(500);
        builder.Property(memory => memory.ForgettingPolicy).HasMaxLength(16);
        builder.Property(memory => memory.Isolation).HasMaxLength(16);
        builder.Property(memory => memory.Extraction).HasColumnType("jsonb");
        builder.HasIndex(memory => new { memory.TenantId, memory.Name });
    }
}

[EntityConfigurationFor(typeof(MemoryDbContext))]
internal sealed class MemoryMessageConfiguration : IEntityTypeConfiguration<MemoryMessage>
{
    public void Configure(EntityTypeBuilder<MemoryMessage> builder)
    {
        builder.ToTable("memory_messages");
        builder.HasKey(message => message.Id);
        builder.Property(message => message.Id).ValueGeneratedNever();
        builder.Property(message => message.Role).HasMaxLength(16);
        builder.Property(message => message.Content).HasMaxLength(MemoryMessage.MaximumContentLength);
        builder.Property(message => message.AgentId).HasMaxLength(MemoryMessage.MaximumTagLength);
        builder.Property(message => message.SessionId).HasMaxLength(MemoryMessage.MaximumTagLength);
        builder.Property(message => message.EndUser).HasMaxLength(MemoryMessage.MaximumTagLength);
        builder.HasOne<MemoryAggregate>().WithMany().HasForeignKey(message => message.MemoryId).OnDelete(DeleteBehavior.Cascade);

        // A message's place is its memory's alone; the extraction reads those that wait in order.
        builder.HasIndex(message => new { message.MemoryId, message.Seq }).IsUnique();
        builder.HasIndex(message => new { message.MemoryId, message.ExtractedAt });

        // Forgetting a user finds their messages across the tenant's memories (C6.4).
        builder.HasIndex(message => new { message.TenantId, message.EndUser });
    }
}

[EntityConfigurationFor(typeof(MemoryDbContext))]
internal sealed class MemoryItemConfiguration : IEntityTypeConfiguration<MemoryItem>
{
    public void Configure(EntityTypeBuilder<MemoryItem> builder)
    {
        builder.ToTable("memory_items");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.Type).HasMaxLength(16);
        builder.Property(item => item.Content).HasMaxLength(MemoryItem.MaximumContentLength);
        builder.Property(item => item.AgentId).HasMaxLength(MemoryMessage.MaximumTagLength);
        builder.Property(item => item.SessionId).HasMaxLength(MemoryMessage.MaximumTagLength);
        builder.Property(item => item.EndUser).HasMaxLength(MemoryMessage.MaximumTagLength);
        builder.HasOne<MemoryAggregate>().WithMany().HasForeignKey(item => item.MemoryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(item => new { item.MemoryId, item.Type, item.CreatedAt });
        builder.HasIndex(item => new { item.TenantId, item.EndUser });
    }
}

/// <summary>Finds the memory a route names, for the permission filter.</summary>
internal sealed class MemoryRefResolver(MemoryDbContext context) : IResourceRefResolver
{
    string IResourceRefResolver.Kind => MemoryResources.Memory;

    public async ValueTask<ResourceRef?> ResolveAsync(HttpContext httpContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (!Guid.TryParse(httpContext.Request.RouteValues[MemoryResources.RouteValue]?.ToString(), out var id))
        {
            return null;
        }

        var found = await context.Memories.Where(memory => memory.Id == id)
            .Select(memory => new { memory.TenantId, memory.OwnerSubject, memory.SharingScope })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return found is null ? null : new ResourceRef(found.TenantId, MemoryResources.Memory, id.ToString(), found.OwnerSubject, found.SharingScope);
    }
}

/// <summary>Measures a tenant's memories for its limit (FR-ADM-007; C3.5).</summary>
internal sealed class MemoryQuotaMeasure(Microsoft.Extensions.DependencyInjection.IServiceScopeFactory scopes) : PrismRag.Abstractions.Operations.IQuotaMeasure
{
    public IReadOnlyCollection<PrismRag.Abstractions.Operations.QuotaKind> Kinds { get; } = [PrismRag.Abstractions.Operations.QuotaKind.Memories];

    public async Task<long> MeasureAsync(PrismRag.SharedKernel.Ids.TenantId workspace, PrismRag.Abstractions.Operations.QuotaKind kind, CancellationToken cancellationToken)
    {
        using (PrismRag.Infrastructure.Tenancy.WorkspaceScope.Begin(workspace))
        {
            await using var scope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateAsyncScope(scopes);
            return await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<MemoryDbContext>(scope.ServiceProvider)
                .Memories.LongCountAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
