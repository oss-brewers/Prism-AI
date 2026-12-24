using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Prism.Agents.Diagnostics;
using Prism.Agents.OpenTelemetry;

namespace Prism.Agents.OpenTelemetry.Tests;

/// <summary>WP-8.1: the telemetry package adds Prism-Agents' source and meter to a host's providers and no exporter, processor or reader (OBS-5;
/// design 11, section 1), and names the service <c>prism-agents</c> only when the host has not named it.</summary>
[Trait("Category", "Component")]
public sealed class NoDefaultExporterTests
{
    [Fact]
    public void The_telemetry_package_adds_sources_and_no_exporter()
    {
        var services = new ServiceCollection();
        services.AddOpenTelemetry().AddPrismAgentsTelemetry();

        services.Where(d => IsExport(d.ServiceType) || IsExport(d.ImplementationType) || IsExport(d.IsKeyedService ? null : d.ImplementationInstance?.GetType()))
            .Should().BeEmpty("the package registers no exporter, processor or reader of its own");
    }

    [Fact]
    public void The_hosts_tracer_and_meter_providers_listen_to_Prism_Agents()
    {
        var spans = new List<Activity>();
        var services = new ServiceCollection();
        services.AddOpenTelemetry().AddPrismAgentsTelemetry()
            .WithTracing(t => t.AddProcessor(new Collect(spans)));
        using var provider = services.BuildServiceProvider();
        _ = provider.GetRequiredService<TracerProvider>();
        var meters = provider.GetRequiredService<MeterProvider>();

        using (var span = PrismAgentsTelemetry.ActivitySource.StartActivity("prism.agents.test"))
        {
            span.Should().NotBeNull("the host's tracer provider listens to the source");
            span!.SetTag(PrismAgentsTelemetryNames.Attributes.TenantId, "acme");
        }

        spans.Should().ContainSingle(s => s.OperationName == "prism.agents.test" && s.Source.Name == PrismAgentsTelemetry.Name);
        meters.Should().NotBeNull();
    }

    [Fact]
    public void The_service_is_named_prism_agents_when_the_host_has_not_named_it()
    {
        Resource(s => s.AddOpenTelemetry().AddPrismAgentsTelemetry()).Should()
            .Contain(PrismAgentsOpenTelemetryExtensions.ServiceNameAttribute, PrismAgentsTelemetry.ServiceName)
            .And.Contain(PrismAgentsOpenTelemetryExtensions.ServiceNamespaceAttribute, PrismAgentsTelemetry.ServiceNamespace);
    }

    [Fact]
    public void A_name_the_host_gave_before_or_after_stands()
    {
        Resource(s => s.AddOpenTelemetry().ConfigureResource(r => r.AddService("prism-rag")).AddPrismAgentsTelemetry())
            [PrismAgentsOpenTelemetryExtensions.ServiceNameAttribute].Should().Be("prism-rag");
        Resource(s => s.AddOpenTelemetry().AddPrismAgentsTelemetry().ConfigureResource(r => r.AddService("prism-rag")))
            [PrismAgentsOpenTelemetryExtensions.ServiceNameAttribute].Should().Be("prism-rag");
    }

    [Fact]
    public void The_builders_take_the_names_one_by_one()
    {
        var services = new ServiceCollection();
        services.AddOpenTelemetry()
            .WithTracing(t => t.AddPrismAgentsInstrumentation())
            .WithMetrics(m => m.AddPrismAgentsInstrumentation());
        using var provider = services.BuildServiceProvider();
        _ = provider.GetRequiredService<TracerProvider>();
        using var span = PrismAgentsTelemetry.ActivitySource.StartActivity("prism.agents.test");
        span.Should().NotBeNull();
        var nulls = () => PrismAgentsOpenTelemetryExtensions.AddPrismAgentsInstrumentation((TracerProviderBuilder)null!);
        nulls.Should().Throw<ArgumentNullException>();
    }

    private static Dictionary<string, object> Resource(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        configure(services);
        using var provider = services.BuildServiceProvider();
        var tracer = provider.GetRequiredService<TracerProvider>();
        return tracer.GetResource().Attributes.ToDictionary(a => a.Key, a => a.Value);
    }

    private static bool IsExport(Type? type)
    {
        for (var t = type; t is not null && t != typeof(object); t = t.BaseType)
        {
            if (t == typeof(MetricReader) || (t.IsGenericType && (t.GetGenericTypeDefinition() == typeof(BaseExporter<>) || t.GetGenericTypeDefinition() == typeof(BaseProcessor<>))))
            {
                return true;
            }
        }

        return false;
    }

    private sealed class Collect(List<Activity> spans) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data)
        {
            if (data.OperationName == "prism.agents.test")
            {
                lock (spans)
                {
                    spans.Add(data);
                }
            }
        }
    }
}
