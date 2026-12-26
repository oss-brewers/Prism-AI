using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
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

    public DbSet<AgentSession> Sessions => Set<AgentSession>();

    public DbSet<SessionMessage> Messages => Set<SessionMessage>();

    public DbSet<Attachment> Attachments => Set<Attachment>();

    public DbSet<ToolCredential> ToolCredentials => Set<ToolCredential>();

    public DbSet<McpServer> McpServers => Set<McpServer>();

    public DbSet<AgentWebhook> Webhooks => Set<AgentWebhook>();

    public DbSet<WebhookCall> WebhookCalls => Set<WebhookCall>();

    public DbSet<AgentSchedule> Schedules => Set<AgentSchedule>();

    public DbSet<SkillSpace> SkillSpaces => Set<SkillSpace>();

    public DbSet<IndexedSkill> Skills => Set<IndexedSkill>();
}

/// <summary>The agents, and the sessions, that are not deleted.</summary>
internal static class LiveAgents
{
    public static IQueryable<Agent> Live(this IQueryable<Agent> agents) => agents.Where(agent => agent.DeletedAt == null);

    public static IQueryable<AgentSession> Live(this IQueryable<AgentSession> sessions) => sessions.Where(session => session.DeletedAt == null);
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
        builder.PrimitiveCollection(agent => agent.Tags).HasColumnType("text[]");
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

[EntityConfigurationFor(typeof(AgentsDbContext))]
internal sealed class AgentSessionConfiguration : IEntityTypeConfiguration<AgentSession>
{
    public void Configure(EntityTypeBuilder<AgentSession> builder)
    {
        builder.ToTable("agent_sessions");
        builder.HasKey(session => session.Id);
        builder.Property(session => session.Id).ValueGeneratedNever();
        builder.Property(session => session.Title).HasMaxLength(AgentSession.MaximumTitleLength);
        builder.Property(session => session.ExternalUser).HasMaxLength(200);
        builder.Property(session => session.ChannelRef).HasMaxLength(200);
        builder.Property(session => session.Variables).HasColumnType("jsonb");
        builder.Property(session => session.SessionState).HasColumnType("jsonb");
        builder.HasIndex(session => new { session.WorkspaceId, session.AgentId, session.UserId, session.UpdatedAt });
        builder.HasOne<Agent>().WithMany().HasForeignKey(session => session.AgentId).OnDelete(DeleteBehavior.Cascade);
    }
}

[EntityConfigurationFor(typeof(AgentsDbContext))]
internal sealed class SessionMessageConfiguration : IEntityTypeConfiguration<SessionMessage>
{
    public void Configure(EntityTypeBuilder<SessionMessage> builder)
    {
        builder.ToTable("session_messages");
        builder.HasKey(message => message.Id);
        builder.Property(message => message.Id).ValueGeneratedNever();
        builder.Property(message => message.Role).HasMaxLength(20);
        builder.PrimitiveCollection(message => message.Attachments).HasColumnType("uuid[]");
        builder.HasIndex(message => new { message.SessionId, message.Seq }).IsUnique();
        builder.HasIndex(message => new { message.RunId, message.Role }).IsUnique().HasFilter("run_id IS NOT NULL");
        builder.HasOne<AgentSession>().WithMany().HasForeignKey(message => message.SessionId).OnDelete(DeleteBehavior.Cascade);
    }
}

[EntityConfigurationFor(typeof(AgentsDbContext))]
internal sealed class AttachmentConfiguration : IEntityTypeConfiguration<Attachment>
{
    public void Configure(EntityTypeBuilder<Attachment> builder)
    {
        builder.ToTable("attachments");
        builder.HasKey(attachment => attachment.Id);
        builder.Property(attachment => attachment.Id).ValueGeneratedNever();
        builder.Ignore(attachment => attachment.Session);
        builder.Property(attachment => attachment.OwnerKind).HasMaxLength(20);
        builder.Property(attachment => attachment.Name).HasMaxLength(Attachment.MaximumNameLength);
        builder.Property(attachment => attachment.MediaType).HasMaxLength(200);
        builder.Property(attachment => attachment.BlobKey).HasMaxLength(1024);
        builder.HasIndex(attachment => new { attachment.OwnerKind, attachment.OwnerId });
        builder.HasIndex(attachment => attachment.ExpiresAt).HasFilter("expires_at IS NOT NULL");
    }
}

[EntityConfigurationFor(typeof(AgentsDbContext))]
internal sealed class ToolCredentialConfiguration : IEntityTypeConfiguration<ToolCredential>
{
    public void Configure(EntityTypeBuilder<ToolCredential> builder)
    {
        builder.ToTable("tool_credentials");
        builder.HasKey(credential => credential.Id);
        builder.Property(credential => credential.Id).ValueGeneratedNever();
        builder.Property(credential => credential.Name).HasMaxLength(ToolCredential.MaximumNameLength);
        builder.Property(credential => credential.Kind).HasMaxLength(ToolCredential.MaximumKindLength);
        builder.Property(credential => credential.SecretRef).HasMaxLength(512);
        builder.HasIndex(credential => new { credential.WorkspaceId, credential.Name }).IsUnique();
    }
}

[EntityConfigurationFor(typeof(AgentsDbContext))]
internal sealed class AgentWebhookConfiguration : IEntityTypeConfiguration<AgentWebhook>
{
    public void Configure(EntityTypeBuilder<AgentWebhook> builder)
    {
        builder.ToTable("agent_webhooks");
        builder.HasKey(webhook => webhook.Id);
        builder.Property(webhook => webhook.Id).ValueGeneratedNever();
        builder.Property(webhook => webhook.PathToken).HasMaxLength(64);
        builder.Property(webhook => webhook.Methods).HasColumnType("jsonb");
        builder.Property(webhook => webhook.Security).HasMaxLength(10);
        builder.Property(webhook => webhook.Header).HasMaxLength(100);
        builder.Property(webhook => webhook.Username).HasMaxLength(200);
        builder.Property(webhook => webhook.Issuer).HasMaxLength(500);
        builder.Property(webhook => webhook.Audience).HasMaxLength(500);
        builder.Property(webhook => webhook.SecretRef).HasMaxLength(512);
        builder.Property(webhook => webhook.IpAllowList).HasColumnType("jsonb");
        builder.Property(webhook => webhook.Schema).HasColumnType("jsonb");
        builder.Property(webhook => webhook.ResponseMode).HasMaxLength(10);
        builder.HasIndex(webhook => new { webhook.AgentId, webhook.PathToken }).IsUnique();
        builder.HasOne<Agent>().WithMany().HasForeignKey(webhook => webhook.AgentId).OnDelete(DeleteBehavior.Cascade);
    }
}

[EntityConfigurationFor(typeof(AgentsDbContext))]
internal sealed class AgentScheduleConfiguration : IEntityTypeConfiguration<AgentSchedule>
{
    public void Configure(EntityTypeBuilder<AgentSchedule> builder)
    {
        builder.ToTable("agent_schedules");
        builder.HasKey(schedule => schedule.Id);
        builder.Property(schedule => schedule.Id).ValueGeneratedNever();
        builder.Property(schedule => schedule.Cron).HasMaxLength(100);
        builder.Property(schedule => schedule.TimeZone).HasMaxLength(64);
        builder.Property(schedule => schedule.Inputs).HasColumnType("jsonb");
        builder.Property(schedule => schedule.MissedRunPolicy).HasMaxLength(10);
        builder.Property(schedule => schedule.LastRunId).HasMaxLength(40);
        builder.Property(schedule => schedule.LastError).HasMaxLength(2000);
        builder.HasIndex(schedule => schedule.AgentId);
        // The runner's look: the enabled schedules that are due, across workspaces.
        builder.HasIndex(schedule => schedule.NextRunAt).HasFilter("enabled");
        builder.HasOne<Agent>().WithMany().HasForeignKey(schedule => schedule.AgentId).OnDelete(DeleteBehavior.Cascade);
    }
}

[EntityConfigurationFor(typeof(AgentsDbContext))]
internal sealed class SkillSpaceConfiguration : IEntityTypeConfiguration<SkillSpace>
{
    public void Configure(EntityTypeBuilder<SkillSpace> builder)
    {
        builder.ToTable("skill_spaces");
        builder.HasKey(space => space.Id);
        builder.Property(space => space.Id).ValueGeneratedNever();
        builder.Property(space => space.Name).HasMaxLength(SkillSpace.MaximumNameLength);
        builder.Property(space => space.Description).HasMaxLength(SkillSpace.MaximumDescriptionLength);
        builder.Property(space => space.IndexIssues).HasColumnType("jsonb");
        builder.HasIndex(space => new { space.WorkspaceId, space.Name }).IsUnique();
    }
}

[EntityConfigurationFor(typeof(AgentsDbContext))]
internal sealed class IndexedSkillConfiguration : IEntityTypeConfiguration<IndexedSkill>
{
    public void Configure(EntityTypeBuilder<IndexedSkill> builder)
    {
        builder.ToTable("skills");
        builder.HasKey(skill => skill.Id);
        builder.Property(skill => skill.Id).ValueGeneratedNever();
        builder.Property(skill => skill.Name).HasMaxLength(IndexedSkill.MaximumNameLength);
        builder.Property(skill => skill.Description).HasMaxLength(IndexedSkill.MaximumDescriptionLength);
        builder.Property(skill => skill.Folder).HasMaxLength(2000);
        builder.PrimitiveCollection(skill => skill.Resources).HasColumnType("text[]");
        builder.PrimitiveCollection(skill => skill.Scripts).HasColumnType("text[]");
        builder.Property(skill => skill.License).HasMaxLength(200);
        builder.Property(skill => skill.Compatibility).HasMaxLength(500);
        builder.HasIndex(skill => new { skill.SpaceId, skill.Name }).IsUnique();
        builder.HasOne<SkillSpace>().WithMany().HasForeignKey(skill => skill.SpaceId).OnDelete(DeleteBehavior.Cascade);
    }
}

[EntityConfigurationFor(typeof(AgentsDbContext))]
internal sealed class WebhookCallConfiguration : IEntityTypeConfiguration<WebhookCall>
{
    public void Configure(EntityTypeBuilder<WebhookCall> builder)
    {
        // The table is partitioned by month and made by the migration's own statement; the key holds the partition key.
        builder.ToTable("webhook_calls");
        builder.HasKey(call => new { call.Id, call.At });
        builder.Property(call => call.Id).HasDefaultValueSql("nextval('webhook_calls_sequence')").ValueGeneratedOnAdd();
        builder.Property(call => call.Method).HasMaxLength(10);
        builder.Property(call => call.Source).HasMaxLength(64);
        builder.Property(call => call.Outcome).HasMaxLength(20);
        builder.HasIndex(call => new { call.WebhookId, call.At });
    }
}

[EntityConfigurationFor(typeof(AgentsDbContext))]
internal sealed class McpServerConfiguration : IEntityTypeConfiguration<McpServer>
{
    public void Configure(EntityTypeBuilder<McpServer> builder)
    {
        builder.ToTable("mcp_servers");
        builder.HasKey(server => server.Id);
        builder.Property(server => server.Id).ValueGeneratedNever();
        builder.Property(server => server.Name).HasMaxLength(McpServer.MaximumNameLength);
        builder.Property(server => server.Transport).HasMaxLength(10);
        builder.Property(server => server.Url).HasMaxLength(2048);
        builder.Property(server => server.Command).HasMaxLength(500);
        builder.Property(server => server.Arguments).HasColumnType("jsonb");
        builder.Property(server => server.Headers).HasColumnType("jsonb");
        builder.Property(server => server.Tools).HasColumnType("jsonb");
        builder.HasIndex(server => new { server.WorkspaceId, server.Name }).IsUnique();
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
