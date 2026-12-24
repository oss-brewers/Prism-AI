using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-0.4: every single-valued extension point the core registers is registered with TryAdd, so that a host's registration made
/// before or after <c>AddPrismAgents</c> wins (design 03, section 4; EXT-1).</summary>
[Trait("Category", "Unit")]
public sealed class ExtensionPointReplacementTests
{
    // The interfaces of the catalogue of design 03, section 3, and of what the host supplies. Each joins the rule as soon as it exists.
    private static readonly string[] Catalogue =
    [
        "IRunStore", "IStepJournal", "ISessionStore", "IUsageStore", "ITenantStore", "IAuditStore", "IFileStore", "IManagementReader", "IRunHost",
        "IGuardedHttpClientFactory", "ITenantResolver", "IPermissionAuthorizer", "ISecretProvider", "IKeyProvider", "IRedactor", "IUserTokenProvider",
        "ITenantConnectionResolver", "IAgentDefinitionSource", "IToolSelector", "IApprovalPolicyOverrides", "ITokenCounter",
    ];

    // Many-valued points accumulate, and options and hosting plumbing are the framework's: neither is replaced by a host's registration.
    private static readonly Type[] Accumulating = [typeof(IHostedService), typeof(Hosting.IRunLifecycleHandler), typeof(IValidateOptions<>), typeof(IConfigureOptions<>), typeof(IPostConfigureOptions<>),
        typeof(IOptionsChangeTokenSource<>), typeof(IOptions<>), typeof(IOptionsSnapshot<>), typeof(IOptionsMonitor<>), typeof(IOptionsFactory<>), typeof(IOptionsMonitorCache<>)];

    public static TheoryData<Type> SingleValued()
    {
        var data = new TheoryData<Type>();
        foreach (var type in RegisteredByCore().Where(t => !IsAccumulating(t)))
        {
            data.Add(type);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SingleValued))]
    public void A_host_registration_made_before_AddPrismAgents_wins(Type service)
    {
        var mine = Substitute(service);
        var services = new ServiceCollection();
        services.AddSingleton(service, mine);
        services.AddPrismAgents();
        services.Where(d => d.ServiceType == service).Should().ContainSingle("the core registers with TryAdd");
        services.BuildServiceProvider().GetRequiredService(service).Should().BeSameAs(mine);
    }

    [Theory]
    [MemberData(nameof(SingleValued))]
    public void A_host_registration_made_after_AddPrismAgents_wins(Type service)
    {
        var mine = Substitute(service);
        var services = new ServiceCollection();
        services.AddPrismAgents();
        services.Replace(ServiceDescriptor.Singleton(service, mine));
        services.BuildServiceProvider().GetRequiredService(service).Should().BeSameAs(mine);
    }

    [Fact]
    public void Every_interface_of_the_catalogue_that_exists_and_has_a_default_is_registered_with_TryAdd()
    {
        var existing = typeof(AgentError).Assembly.GetExportedTypes().Concat(typeof(PrismAgentsServiceCollectionExtensions).Assembly.GetExportedTypes())
            .Where(t => t.IsInterface && Catalogue.Contains(t.Name, StringComparer.Ordinal)).ToList();
        var singleValued = RegisteredByCore().Where(t => !IsAccumulating(t)).ToList();
        existing.Where(RegisteredByCore().Contains).Should().OnlyContain(t => singleValued.Contains(t));

        // The single-valued registration of today is the clock. The catalogue's interfaces arrive with phases 1 to 3.
        singleValued.Should().Contain(typeof(TimeProvider));
    }

    private static List<Type> RegisteredByCore()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents();
        return [.. services.Select(d => d.ServiceType).Distinct()];
    }

    private static bool IsAccumulating(Type type) => Accumulating.Contains(type.IsGenericType ? type.GetGenericTypeDefinition() : type);

    private static object Substitute(Type service) =>
        service == typeof(TimeProvider) ? new Microsoft.Extensions.Time.Testing.FakeTimeProvider() : NSubstitute.Substitute.For([service], []);
}
