using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Infrastructure.Persistence;
using Prism.Studio.Kernel;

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
        builder.Property(token => token.Prefix).HasMaxLength(ScimTokenSecret.PrefixLength);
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
        builder.Navigation(group => group.Members).UsePropertyAccessMode(PropertyAccessMode.Field);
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
