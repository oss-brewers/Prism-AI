using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PrismRag.Channels.Domain;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Channels.Infrastructure;

/// <summary>The persistence module of channels: its history table is <c>__migrations_channels</c>.</summary>
internal sealed class ChannelsPersistence : IPersistenceModule
{
    public static string Name => "channels";
}

/// <summary>The channel tables of design document 02, section 4.10 (WP-8.6).</summary>
internal sealed class ChannelsDbContext(DbContextOptions<ChannelsDbContext> options) : ModuleDbContext<ChannelsPersistence>(options)
{
    public DbSet<Channel> Channels => Set<Channel>();

    public DbSet<ChannelConversation> Conversations => Set<ChannelConversation>();
}

[EntityConfigurationFor(typeof(ChannelsDbContext))]
internal sealed class ChannelConfiguration : IEntityTypeConfiguration<Channel>
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<Channel> builder)
    {
        builder.ToTable("channels");
        builder.HasKey(channel => channel.Id);
        builder.Property(channel => channel.Id).ValueGeneratedNever();
        builder.Property(channel => channel.PluginId).HasMaxLength(100);
        builder.Property(channel => channel.Name).HasMaxLength(Channel.MaximumNameLength);
        builder.Property(channel => channel.TargetKind).HasMaxLength(16);
        builder.Property(channel => channel.TargetId).HasMaxLength(100);
        builder.Property(channel => channel.Settings).HasColumnType("jsonb");
        builder.Property(channel => channel.SecretRef).HasMaxLength(500);
        builder.Property(channel => channel.GroupMode).HasMaxLength(16);
        builder.Property(channel => channel.Runtime).HasColumnType("jsonb").HasConversion(
            value => JsonSerializer.Serialize(value, _json),
            text => JsonSerializer.Deserialize<ChannelRuntime>(text, _json)!,
            new ValueComparer<ChannelRuntime>((left, right) => left == right, value => value.GetHashCode(), value => value));
        builder.HasIndex(channel => new { channel.WorkspaceId, channel.Name }).IsUnique();
        builder.HasIndex(channel => channel.Enabled);
    }
}

[EntityConfigurationFor(typeof(ChannelsDbContext))]
internal sealed class ChannelConversationConfiguration : IEntityTypeConfiguration<ChannelConversation>
{
    public void Configure(EntityTypeBuilder<ChannelConversation> builder)
    {
        builder.ToTable("channel_conversations");
        builder.HasKey(conversation => conversation.Id);
        builder.Property(conversation => conversation.Id).ValueGeneratedNever();
        builder.Property(conversation => conversation.ConversationKey).HasMaxLength(500);
        builder.HasOne<Channel>().WithMany().HasForeignKey(conversation => conversation.ChannelId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(conversation => new { conversation.ChannelId, conversation.ConversationKey }).IsUnique();
    }
}
