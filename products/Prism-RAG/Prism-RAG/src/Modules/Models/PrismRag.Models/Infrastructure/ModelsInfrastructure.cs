using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Options;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Models.Contracts;
using PrismRag.Models.Domain;
using PrismRag.SharedKernel;

namespace PrismRag.Models.Infrastructure;

/// <summary>The persistence module of the models: its history table is <c>__migrations_models</c>.</summary>
internal sealed class ModelsPersistence : IPersistenceModule
{
    public static string Name => "models";
}

/// <summary>The models' tables of design document 02, section 4.2: <c>provider_instances</c>, <c>instance_models</c>, <c>default_models</c>, <c>model_groups</c>, <c>usage_events</c> and <c>usage_daily</c>.</summary>
internal sealed class ModelsDbContext(DbContextOptions<ModelsDbContext> options) : ModuleDbContext<ModelsPersistence>(options)
{
    public DbSet<ProviderInstance> ProviderInstances => Set<ProviderInstance>();

    public DbSet<InstanceModel> InstanceModels => Set<InstanceModel>();

    public DbSet<DefaultModel> DefaultModels => Set<DefaultModel>();

    public DbSet<ModelGroup> ModelGroups => Set<ModelGroup>();

    public DbSet<Usage.UsageEventRow> UsageEvents => Set<Usage.UsageEventRow>();

    public DbSet<Usage.UsageDailyRow> UsageDaily => Set<Usage.UsageDailyRow>();
}

[EntityConfigurationFor(typeof(ModelsDbContext))]
internal sealed class ProviderInstanceConfiguration : IEntityTypeConfiguration<ProviderInstance>
{
    public void Configure(EntityTypeBuilder<ProviderInstance> builder)
    {
        builder.ToTable("provider_instances");
        builder.HasKey(instance => instance.Id);
        builder.Property(instance => instance.Id).ValueGeneratedNever();
        builder.Property(instance => instance.ProviderId).HasMaxLength(100);
        builder.Property(instance => instance.Name).HasMaxLength(ProviderInstance.MaximumNameLength);
        builder.Property(instance => instance.BaseUrl).HasColumnName("base_url").HasMaxLength(2000);
        builder.Property(instance => instance.Region).HasMaxLength(100);
        builder.Property(instance => instance.Settings).HasColumnType("jsonb");
        builder.Property(instance => instance.SecretRef).HasMaxLength(500);
        builder.Property(instance => instance.CredentialHint).HasMaxLength(20);
        builder.Ignore(instance => instance.SettingValues);
        builder.Ignore(instance => instance.DomainEvents);
        builder.HasIndex(instance => new { instance.WorkspaceId, instance.ProviderId, instance.Name }).IsUnique();
        builder.HasMany(instance => instance.Models).WithOne().HasForeignKey(model => model.InstanceId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(instance => instance.Models).HasField("_models").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

[EntityConfigurationFor(typeof(ModelsDbContext))]
internal sealed class InstanceModelConfiguration : IEntityTypeConfiguration<InstanceModel>
{
    public void Configure(EntityTypeBuilder<InstanceModel> builder)
    {
        builder.ToTable("instance_models");
        builder.HasKey(model => model.Id);
        builder.Property(model => model.Id).ValueGeneratedNever();
        builder.Property(model => model.ModelName).HasMaxLength(InstanceModel.MaximumNameLength);
        builder.Property(model => model.Capabilities).HasConversion<int?>();
        builder.Property(model => model.TokenizerId).HasMaxLength(100);
        builder.HasIndex(model => new { model.InstanceId, model.ModelName }).IsUnique();
    }
}

[EntityConfigurationFor(typeof(ModelsDbContext))]
internal sealed class DefaultModelConfiguration : IEntityTypeConfiguration<DefaultModel>
{
    public void Configure(EntityTypeBuilder<DefaultModel> builder)
    {
        builder.ToTable("default_models");
        builder.HasKey(row => new { row.WorkspaceId, row.Capability });
        builder.Property(row => row.Capability).HasMaxLength(50);
        builder.Property(row => row.Model).HasMaxLength(InstanceModel.MaximumNameLength);
        builder.Property(row => row.Instance).HasMaxLength(ProviderInstance.MaximumNameLength);
        builder.Property(row => row.Provider).HasMaxLength(100);
        builder.Ignore(row => row.Reference);
    }
}

[EntityConfigurationFor(typeof(ModelsDbContext))]
internal sealed class ModelGroupConfiguration : IEntityTypeConfiguration<ModelGroup>
{
    public void Configure(EntityTypeBuilder<ModelGroup> builder)
    {
        builder.ToTable("model_groups");
        builder.HasKey(group => group.Id);
        builder.Property(group => group.Id).ValueGeneratedNever();
        builder.Property(group => group.Name).HasMaxLength(ModelGroup.MaximumNameLength);
        builder.Property(group => group.Description).HasMaxLength(ModelGroup.MaximumDescriptionLength);
        builder.Property(group => group.MembersJson).HasColumnName("members").HasColumnType("jsonb");
        builder.Ignore(group => group.Members);
        builder.Ignore(group => group.Reference);
        builder.HasIndex(group => new { group.WorkspaceId, group.Name }).IsUnique();
    }
}

/// <summary>The models' options, under <c>Prism:Rag:Models</c>.</summary>
internal sealed class ModelsOptions
{
    public const string Section = "Prism:Rag:Models";

    /// <summary>
    /// The default models a new workspace starts with (FR-MOD-010), by capability, each a reference such as
    /// <c>Prism:Rag:Models:PlatformDefaults:chat = gpt-4o@main@openai</c>.
    /// </summary>
    public Dictionary<string, string> PlatformDefaults { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>Stops the host at start-up when a platform default names a capability without a default, or is not a model reference.</summary>
internal sealed class ModelsOptionsValidator : IValidateOptions<ModelsOptions>
{
    public ValidateOptionsResult Validate(string? name, ModelsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        foreach (var (capability, model) in options.PlatformDefaults)
        {
            if (DefaultCapabilities.Required(capability) is null)
            {
                failures.Add($"{ModelsOptions.Section}:PlatformDefaults:{capability} names no capability with a default. The capabilities are: {string.Join(", ", DefaultCapabilities.All.Select(entry => entry.Name))}.");
            }

            if (!ModelRef.TryParse(model, out _))
            {
                failures.Add($"{ModelsOptions.Section}:PlatformDefaults:{capability} is '{model}', which is not a model reference such as gpt-4o@main@openai.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>
/// Gives a new workspace the operator's platform default models (FR-MOD-010). A default names an instance by name, so
/// it applies once the workspace has an instance of that name; until then a feature that resolves it is told so.
/// </summary>
internal sealed class PlatformDefaultModelsSeeder(ModelsDbContext context, IOptions<ModelsOptions> options, TimeProvider timeProvider) : IIntegrationEventHandler<WorkspaceCreated>
{
    /// <summary>The consumer's name, which its inbox records and its bus subscription carry.</summary>
    public const string Consumer = "models.platform_defaults";

    // The inbox runs the handler, and saves its changes, in the scope of the workspace the event names.
    public async Task<Result> HandleAsync(WorkspaceCreated integrationEvent, IntegrationEventContext eventContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (options.Value.PlatformDefaults.Count == 0)
        {
            return Result.Success();
        }

        var existing = await context.DefaultModels.Where(row => row.WorkspaceId == integrationEvent.WorkspaceId).Select(row => row.Capability).ToListAsync(cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        foreach (var (capability, model) in options.Value.PlatformDefaults.Where(entry => !existing.Contains(entry.Key)))
        {
            context.DefaultModels.Add(new DefaultModel(integrationEvent.WorkspaceId, capability, ModelRef.Parse(model), now));
        }

        return Result.Success();
    }
}
