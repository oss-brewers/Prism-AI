using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Parsing.Office;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ParsingOfficePlugin))]

namespace PrismRag.Plugins.Parsing.Office;

/// <summary>
/// The Office parsers: Word, Excel and PowerPoint through OpenXML, in process; their 97–2003 formats through the legacy
/// readers, in the parser host; and, when <c>ConverterEndpoint</c> is set, the office converter for the legacy files the
/// readers cannot read.
/// </summary>
public sealed class ParsingOfficePlugin() : PrismRagPluginBase(PluginId, "Office parsers", PortId.DocumentParser)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "parsing.office";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(OfficeParsingOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddDocumentParser<DocxParser>().AddDocumentParser<XlsxParser>().AddDocumentParser<PptxParser>().AddDocumentParser<LegacyOfficeParser>();
        if (!string.IsNullOrWhiteSpace(builder.Configuration[nameof(OfficeParsingOptions.ConverterEndpoint)]))
        {
            // A conversion takes long; the converter's own time limit (ConverterTimeout) bounds each attempt.
            builder.Services.AddHttpClient(RemoteOfficeConverter.ClientName, client => client.Timeout = Timeout.InfiniteTimeSpan).AddStandardResilienceHandler(resilience =>
            {
                resilience.AttemptTimeout.Timeout = TimeSpan.FromHours(1);
                resilience.TotalRequestTimeout.Timeout = TimeSpan.FromHours(3);
                resilience.CircuitBreaker.SamplingDuration = TimeSpan.FromHours(2);
                resilience.Retry.MaxRetryAttempts = 2;
            });
            builder.Services.AddSingleton<IOfficeConverter, RemoteOfficeConverter>();
        }
    }
}
