using PrismRag.Abstractions.Access;
using System.Text.Json;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.Agents.Infrastructure;
using PrismRag.AI.Canvas;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Application;

internal sealed record ExportAgentQuery(WorkspaceId Workspace, AgentId Agent) : IQuery<AgentExport>;

internal sealed record ImportAgentCommand(WorkspaceId Workspace, AgentExport Export) : ICommand<ImportAgentResponse>;

/// <summary>
/// Exports an agent's draft (FR-AGT-005): its datasets by name in place of their ids, and the models, datasets, tools and
/// credentials it needs listed by name. A canvas never holds a secret's value, only the variable that stands for it, so
/// nothing is removed to keep secrets out.
/// </summary>
internal sealed class ExportAgentHandler(AgentsDbContext context, NodeCatalog catalog, IDatasetDirectory datasets) : IQueryHandler<ExportAgentQuery, AgentExport>
{
    public async Task<Result<AgentExport>> HandleAsync(ExportAgentQuery query, CancellationToken cancellationToken)
    {
        if (await Agents.FindAsync(context, query.Agent, cancellationToken).ConfigureAwait(false) is not { } agent)
        {
            return Agents.NotFound;
        }

        var document = CanvasSerializer.Deserialize(agent.Draft);
        var references = CanvasResources.Find(document, catalog);
        var ids = references.Where(reference => reference.Kind == CanvasResources.Dataset)
            .Select(reference => DatasetId.TryParse(reference.Value, out var id) ? id : (DatasetId?)null).OfType<DatasetId>().Distinct().ToList();
        var names = (await datasets.NamesAsync(ids, cancellationToken).ConfigureAwait(false)).ToDictionary(dataset => dataset.Id.ToString(), dataset => dataset.Name, StringComparer.Ordinal);
        var exported = CanvasResources.Map(document, catalog, CanvasResources.Dataset, value => names.GetValueOrDefault(value));
        var resources = new AgentExportResources(
            Distinct(references, CanvasResources.Model, value => value),
            Distinct(references, CanvasResources.Dataset, value => names.GetValueOrDefault(value) ?? value),
            Distinct(references, CanvasResources.Tool, value => value),
            Distinct(references, CanvasResources.Credential, value => value));
        return new AgentExport(AgentExport.CurrentFormat, agent.Name, agent.Description, [.. agent.Tags], Agents.Json(CanvasSerializer.Serialize(exported)), resources);
    }

    private static List<string> Distinct(IReadOnlyList<CanvasResources.Reference> references, string kind, Func<string, string> name) =>
        [.. references.Where(reference => reference.Kind == kind).Select(reference => name(reference.Value)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}

/// <summary>
/// Imports an export as a new private agent of the caller (FR-AGT-005): its datasets mapped by name to those of the
/// workspace the caller may read, its canvas upgraded to the current schema, and every model, dataset and tool the
/// workspace cannot satisfy reported, not refused; its checklist names them too.
/// </summary>
internal sealed class ImportAgentHandler(AgentsDbContext context, IWorkspaceContext workspace, NodeCatalog catalog, IDatasetDirectory datasets, CanvasResourceChecker checker, TimeProvider timeProvider)
    : ICommandHandler<ImportAgentCommand, ImportAgentResponse>
{
    public async Task<Result<ImportAgentResponse>> HandleAsync(ImportAgentCommand command, CancellationToken cancellationToken)
    {
        var export = command.Export;
        if (workspace.User is not { } owner)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "An agent is imported by a user.");
        }

        if (export.Format != AgentExport.CurrentFormat || export.Canvas.ValueKind != JsonValueKind.Object)
        {
            return new ValidationError([new("format", $"This is not an export of an agent in the format '{AgentExport.CurrentFormat}'.")], AgentsErrors.ImportInvalid);
        }

        var read = AgentCanvas.Read(export.Canvas.GetRawText());
        if (read.IsFailure)
        {
            return new ValidationError([new("canvas", read.Error.Message)], AgentsErrors.ImportInvalid);
        }

        var names = CanvasResources.Find(read.Value, catalog).Where(reference => reference.Kind == CanvasResources.Dataset).Select(reference => reference.Value).Distinct(StringComparer.Ordinal).ToList();
        var found = await datasets.FindByNameAsync(names, cancellationToken).ConfigureAwait(false);
        var byName = found.GroupBy(dataset => dataset.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.First().Id.ToString(), StringComparer.OrdinalIgnoreCase);
        var document = CanvasResources.Map(read.Value, catalog, CanvasResources.Dataset, name => byName.GetValueOrDefault(name));

        var created = Agent.Create(AgentId.New(new IdFactory(timeProvider)), command.Workspace, owner, export.Name, export.Description, SharingScope.Private, export.Tags, AgentCanvas.Draft(document), timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return created.Error;
        }

        var problems = await checker.ProblemsAsync(document, cancellationToken).ConfigureAwait(false);
        context.Agents.Add(created.Value);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ImportAgentResponse(
            Agents.ToDto(created.Value),
            [.. problems.Select(problem => new MissingResource(problem.Reference.Kind, problem.Reference.Value)).Distinct()]);
    }
}
