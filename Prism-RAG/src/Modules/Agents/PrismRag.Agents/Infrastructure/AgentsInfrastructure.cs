using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Infrastructure;

/// <summary>The persistence module of the agents: its history table is <c>__migrations_agents</c>.</summary>
internal sealed class AgentsPersistence : IPersistenceModule
{
    public static string Name => "agents";
}

/// <summary>The agent tables of design document 02, section 4.7: <c>agents</c>, <c>agent_versions</c> and <c>agent_templates</c> (WP-6.3).</summary>
internal sealed class AgentsDbContext(DbContextOptions<AgentsDbContext> options) : ModuleDbContext<AgentsPersistence>(options)
{
    public DbSet<Agent> Agents => Set<Agent>();

    public DbSet<AgentVersion> Versions => Set<AgentVersion>();

    public DbSet<AgentTemplate> Templates => Set<AgentTemplate>();
}

/// <summary>The agents that are not deleted.</summary>
internal static class LiveAgents
{
    public static IQueryable<Agent> Live(this IQueryable<Agent> agents) => agents.Where(agent => agent.DeletedAt == null);
}

[EntityConfigurationFor(typeof(AgentsDbContext))]
internal sealed class AgentConfiguration : IEntityTypeConfiguration<Agent>
{
    public void Configure(EntityTypeBuilder<Agent> builder)
    {
        builder.ToTable("agents");
        builder.HasKey(agent => agent.Id);
        builder.Property(agent => agent.Id).ValueGeneratedNever();
        builder.Ignore(agent => agent.DomainEvents);
        builder.Property(agent => agent.Name).HasMaxLength(Agent.MaximumNameLength);
        builder.Property(agent => agent.Description).HasMaxLength(Agent.MaximumDescriptionLength);
        builder.Property(agent => agent.Kind).HasMaxLength(20);
        builder.Property(agent => agent.SharingScope).HasConversion<string>().HasMaxLength(20);
        builder.Property(agent => agent.Tags).HasColumnType("text[]");
        builder.Property(agent => agent.Draft).HasColumnType("jsonb");
        builder.Property(agent => agent.DraftHash).HasMaxLength(64);
        builder.HasIndex(agent => new { agent.WorkspaceId, agent.DeletedAt, agent.UpdatedAt });
        builder.HasIndex(agent => agent.Tags).HasMethod("gin");
    }
}

[EntityConfigurationFor(typeof(AgentsDbContext))]
internal sealed class AgentVersionConfiguration : IEntityTypeConfiguration<AgentVersion>
{
    public void Configure(EntityTypeBuilder<AgentVersion> builder)
    {
        builder.ToTable("agent_versions");
        builder.HasKey(version => version.Id);
        builder.Property(version => version.Id).ValueGeneratedNever();
        builder.Property(version => version.Name).HasMaxLength(AgentVersion.MaximumNameLength);
        builder.Property(version => version.Notes).HasMaxLength(AgentVersion.MaximumNotesLength);
        builder.Property(version => version.Definition).HasColumnType("jsonb");
        builder.Property(version => version.DefinitionHash).HasMaxLength(64);
        builder.HasIndex(version => new { version.AgentId, version.Number }).IsUnique();
        builder.HasIndex(version => new { version.AgentId, version.DefinitionHash });
        builder.HasOne<Agent>().WithMany().HasForeignKey(version => version.AgentId).OnDelete(DeleteBehavior.Cascade);
    }
}

[EntityConfigurationFor(typeof(AgentsDbContext))]
internal sealed class AgentTemplateConfiguration : IEntityTypeConfiguration<AgentTemplate>
{
    public void Configure(EntityTypeBuilder<AgentTemplate> builder)
    {
        builder.ToTable("agent_templates");
        builder.HasKey(template => new { template.Slug, template.Locale });
        builder.Property(template => template.Slug).HasMaxLength(100);
        builder.Property(template => template.Locale).HasMaxLength(35);
        builder.Property(template => template.Title).HasMaxLength(200);
        builder.Property(template => template.Description).HasMaxLength(2000);
        builder.Property(template => template.Category).HasMaxLength(50);
        builder.Property(template => template.Kind).HasMaxLength(20);
        builder.Property(template => template.Definition).HasColumnType("jsonb");
    }
}

/// <summary>Finds the agent a route names in <c>{agentId}</c>, in the workspace the request acts in, for the permission filter.</summary>
internal sealed class AgentRefResolver(AgentsDbContext context) : IResourceRefResolver
{
    string IResourceRefResolver.Kind => AgentsResources.Agent;

    public async ValueTask<ResourceRef?> ResolveAsync(HttpContext httpContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (!AgentId.TryParse(httpContext.Request.RouteValues[AgentsResources.AgentRouteValue]?.ToString(), out var id))
        {
            return null;
        }

        var found = await context.Agents.Live().Where(agent => agent.Id == id)
            .Select(agent => new { agent.WorkspaceId, agent.OwnerUserId, agent.SharingScope })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return found is null ? null : new ResourceRef(found.WorkspaceId, AgentsResources.Agent, id.ToString(), found.OwnerUserId, found.SharingScope);
    }
}
