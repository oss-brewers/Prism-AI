using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Prism.Studio.Identity.Domain;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel;

namespace Prism.Studio.Identity.Infrastructure;

[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class ScimTokenConfiguration : IEntityTypeConfiguration<ScimToken>
{
    public void Configure(EntityTypeBuilder<ScimToken> builder)
    {
        builder.ToTable("scim_tokens");
        builder.HasKey(token => token.Id);
        builder.Property(token => token.Id).ValueGeneratedNever();
        builder.Property(token => token.Name).HasMaxLength(ScimToken.MaximumNameLength);
        builder.Property(token => token.Prefix).HasMaxLength(ApiKeySecret.PrefixLength);
        builder.Property(token => token.TokenHash).HasMaxLength(64);
        builder.HasIndex(token => token.Prefix).IsUnique();
    }
}

[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class ProvisionedUserConfiguration : IEntityTypeConfiguration<ProvisionedUser>
{
    public void Configure(EntityTypeBuilder<ProvisionedUser> builder)
    {
        builder.ToTable("scim_users");
        builder.HasKey(user => user.UserId);
        builder.Property(user => user.UserName).HasMaxLength(ProvisionedUser.MaximumLength);
        builder.Property(user => user.ExternalId).HasMaxLength(ProvisionedUser.MaximumLength);
        builder.HasIndex(user => user.ExternalId);
        builder.HasOne<User>().WithOne().HasForeignKey<ProvisionedUser>(user => user.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class GroupConfiguration : IEntityTypeConfiguration<Group>
{
    public void Configure(EntityTypeBuilder<Group> builder)
    {
        builder.ToTable("groups");
        builder.HasKey(group => group.Id);
        builder.Property(group => group.Id).ValueGeneratedNever();
        builder.Property(group => group.DisplayName).HasMaxLength(Group.MaximumNameLength);
        builder.Property(group => group.ExternalId).HasMaxLength(ProvisionedUser.MaximumLength);
        builder.HasIndex(group => group.DisplayName);
        builder.HasIndex(group => group.ExternalId);
        builder.HasMany(group => group.Members).WithOne().HasForeignKey(member => member.GroupId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(group => group.Roles).WithOne().HasForeignKey(role => role.GroupId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(group => group.Members).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(group => group.Roles).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class GroupMemberConfiguration : IEntityTypeConfiguration<GroupMember>
{
    public void Configure(EntityTypeBuilder<GroupMember> builder)
    {
        builder.ToTable("group_members");
        builder.HasKey(member => new { member.GroupId, member.UserId });
        builder.HasIndex(member => member.UserId);
        builder.HasOne<User>().WithMany().HasForeignKey(member => member.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class GroupWorkspaceRoleConfiguration : IEntityTypeConfiguration<GroupWorkspaceRole>
{
    public void Configure(EntityTypeBuilder<GroupWorkspaceRole> builder)
    {
        builder.ToTable("group_workspace_roles");
        builder.HasKey(role => new { role.GroupId, role.WorkspaceId });
        builder.HasIndex(role => role.WorkspaceId);
        builder.Property(role => role.Role).HasConversion(role => role.ToWireName(), name => RoleColumn.Parse(name)).HasMaxLength(10);
        builder.HasOne<Workspace>().WithMany().HasForeignKey(role => role.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>
/// <c>resource_grants</c> (FR-ID-024): one grant per principal and resource, found by resource and by principal; under the
/// workspace's row-level security, as a workspace's own rows.
/// </summary>
[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class ResourceGrantConfiguration : IEntityTypeConfiguration<ResourceGrant>
{
    public void Configure(EntityTypeBuilder<ResourceGrant> builder)
    {
        builder.ToTable("resource_grants");
        builder.HasKey(grant => grant.Id);
        builder.Property(grant => grant.Id).ValueGeneratedNever();
        builder.Property(grant => grant.ResourceKind).HasMaxLength(30);
        builder.Property(grant => grant.ResourceId).HasMaxLength(ResourceGrant.MaximumResourceIdLength);
        builder.Property(grant => grant.PrincipalKind).HasMaxLength(10);
        builder.Property(grant => grant.Role).HasConversion(role => role.ToWireName(), name => RoleColumn.Parse(name)).HasMaxLength(10);
        builder.HasIndex(grant => new { grant.WorkspaceId, grant.ResourceKind, grant.ResourceId, grant.PrincipalKind, grant.PrincipalId }).IsUnique();
        builder.HasIndex(grant => new { grant.PrincipalKind, grant.PrincipalId });
        builder.HasOne<Workspace>().WithMany().HasForeignKey(grant => grant.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
    }
}
