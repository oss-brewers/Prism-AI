using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;
using Prism.Studio.Telemetry;

namespace Prism.Studio.Host.Tests;

/// <summary>T11.4: what the host registers equals <c>deploy/telemetry.json</c> (L11, section 5): the activity sources, every instrument with its kind
/// and unit, and the spans; the overview dashboard draws every instrument.</summary>
public sealed class TelemetryNamesTests
{
    private static readonly string Deploy = Path.Combine(ProductRoot(), "deploy");

    private static JsonElement List() => JsonElement.Parse(File.ReadAllText(Path.Combine(Deploy, "telemetry.json")));

    private static string ProductRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Prism.Studio.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("The product's root (Prism.Studio.slnx) is not above the test's folder.");
    }

    private static List<(string Name, string Kind, string? Unit)> Registered()
    {
        RuntimeHelpers.RunClassConstructor(typeof(StudioInstruments).TypeHandle);
        var found = new List<(string, string, string?)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == StudioTelemetry.Meter.Name)
                {
                    var type = instrument.GetType();
                    found.Add((instrument.Name, type.IsGenericType ? type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)] : type.Name, instrument.Unit));
                }
            },
        };
        listener.Start();
        return found;
    }

    [Fact]
    public void Every_instrument_is_the_committed_list_with_its_kind_and_unit()
    {
        var committed = List().GetProperty("instruments").EnumerateArray()
            .Select(i => (i.GetProperty("name").GetString()!, i.GetProperty("kind").GetString()!, (string?)i.GetProperty("unit").GetString())).ToList();
        Registered().Should().BeEquivalentTo(committed);
    }

    [Fact]
    public void The_sources_service_and_meter_are_the_committed_ones()
    {
        var list = List();
        StudioTelemetry.SourceNames.Should().Equal(list.GetProperty("sources").EnumerateArray().Select(s => s.GetString()));
        StudioTelemetry.Meter.Name.Should().Be(list.GetProperty("meter").GetString());
        StudioTelemetry.ServiceName.Should().Be(list.GetProperty("service").GetProperty("name").GetString());
        list.GetProperty("spans").EnumerateArray().Select(s => s.GetProperty("source").GetString()).Should().OnlyContain(s => StudioTelemetry.SourceNames.Contains(s!));
    }

    // A design host whose planes are all over HTTP loads no component, and needs no database to compose.
    private static readonly (string, string)[] Design =
    [
        ("Prism:Studio:Host:Roles", "design"), ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
        ("Prism:Studio:Planes:Model:Binding", "Http"), ("Prism:Studio:Planes:Model:Address", "http://gateway"),
        ("Prism:Studio:Planes:Agent:Binding", "Http"), ("Prism:Studio:Planes:Agent:Address", "http://agents"),
        ("Prism:Studio:Planes:Run:Binding", "Http"), ("Prism:Studio:Planes:Run:Address", "http://workflow"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=localhost;Database=studio"),
    ];

    [Fact]
    public void A_host_with_an_endpoint_exports_studios_sources_and_one_without_exports_nothing()
    {
        var with = HostCompositionTests.Builder([.. Design, ("Prism:Studio:Telemetry:Otlp:Endpoint", "http://collector:4318")]);
        with.AddPrismStudioHost();
        using (var provider = with.Services.BuildServiceProvider())
        {
            provider.GetService<TracerProvider>().Should().NotBeNull();
        }

        var without = HostCompositionTests.Builder(Design);
        without.AddPrismStudioHost();
        using (var provider = without.Services.BuildServiceProvider())
        {
            provider.GetService<TracerProvider>().Should().BeNull();
        }
    }

    [Fact]
    public void The_overview_dashboard_draws_every_instrument()
    {
        var overview = File.ReadAllText(Path.Combine(Deploy, "dashboards", "prism-studio-overview.json"));
        var titles = JsonElement.Parse(overview).GetProperty("panels").EnumerateArray().Select(p => p.GetProperty("title").GetString()).ToList();
        titles.Should().BeEquivalentTo(List().GetProperty("instruments").EnumerateArray().Select(i => i.GetProperty("name").GetString()));
    }
}
