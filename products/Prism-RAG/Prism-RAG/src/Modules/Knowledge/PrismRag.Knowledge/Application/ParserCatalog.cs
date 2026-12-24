using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Documents;
using PrismRag.Infrastructure.ParserHosting;
using PrismRag.Knowledge.Contracts;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;

namespace PrismRag.Knowledge.Application;

/// <summary>The parsers of the deployment, as the catalogue lists them for the workspace the request acts in.</summary>
internal sealed record ListParsersQuery : IQuery<IReadOnlyList<ParserCatalogItem>>;

/// <summary>
/// The parser catalogue (FR-PARSE-014): every registered parser with its descriptor and whether it can be used now. A parser
/// is unavailable when it says so (a service not configured), when it runs in the parser host and no host process can be
/// started, or when it calls a kind of model that has no default in the workspace; the reason says which. The selection of
/// parsers skips one that is unavailable, so that the interface offers only what works.
/// </summary>
internal sealed class ListParsersHandler(IEnumerable<IDocumentParser> parsers, IModelResolver models, IServiceProvider services) : IQueryHandler<ListParsersQuery, IReadOnlyList<ParserCatalogItem>>
{
    private static readonly (ModelCapabilities Capability, string Name)[] _models = [(ModelCapabilities.Vision, "vision"), (ModelCapabilities.SpeechToText, "speech-to-text")];

    public async Task<Result<IReadOnlyList<ParserCatalogItem>>> HandleAsync(ListParsersQuery query, CancellationToken cancellationToken)
    {
        var hostFailure = services.GetService<ParserHostPool>()?.Health.LastStartFailure;
        var registry = new ParserRegistry(parsers, id => hostFailure is null || parsers.First(parser => parser.Descriptor.Id == id).Descriptor.Isolation != IsolationMode.ParserHost);
        var missing = new Dictionary<ModelCapabilities, string?>();
        foreach (var (capability, name) in _models)
        {
            if (registry.Parsers.Any(parser => parser.Descriptor.RequiredModels.HasFlag(capability)))
            {
                try
                {
                    await models.ResolveDefaultAsync(capability, cancellationToken).ConfigureAwait(false);
                    missing[capability] = null;
                }
                catch (ModelResolutionException)
                {
                    missing[capability] = $"The workspace has no default {name} model; choose one under default models.";
                }
            }
        }

        var items = new List<ParserCatalogItem>();
        foreach (var entry in registry.Catalog())
        {
            var descriptor = entry.Descriptor;
            var reason = entry.IsAvailable ? null : entry.Reason;
            if (reason is null && !entry.IsAvailable)
            {
                reason = hostFailure is null ? "It cannot run on this deployment now." : $"No parser host process can be started: {hostFailure}";
            }

            reason ??= _models.Where(model => descriptor.RequiredModels.HasFlag(model.Capability)).Select(model => missing.GetValueOrDefault(model.Capability)).FirstOrDefault(text => text is not null);
            items.Add(new ParserCatalogItem(
                descriptor.Id,
                descriptor.DisplayName,
                descriptor.Version,
                descriptor.Formats,
                descriptor.Isolation switch { IsolationMode.ParserHost => "parserHost", IsolationMode.Remote => "remote", _ => "inProcess" },
                descriptor.ProducesPositions,
                [.. _models.Where(model => descriptor.RequiredModels.HasFlag(model.Capability)).Select(model => model.Name)],
                reason is null,
                reason,
                descriptor.OptionsSchema.Root.Clone()));
        }

        return items;
    }
}
