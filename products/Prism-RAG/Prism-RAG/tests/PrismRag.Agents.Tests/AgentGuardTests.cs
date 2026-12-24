using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Agents.Application;
using PrismRag.Agents.Contracts;
using PrismRag.AI.Runs;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Tests;

/// <summary>
/// What the handlers answer when the permission filter is not in front of them: an agent that is not there, or work
/// without a user, which the routes never let through.
/// </summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class AgentGuardTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    private static readonly AgentId _missing = AgentId.New();

    [Fact]
    public async Task Every_command_and_query_about_an_agent_that_is_not_there__answers_not_found()
    {
        var workspace = WorkspaceId.Parse(fixture.Team);
        var canvas = JsonDocument.Parse(Canvases.Agent()).RootElement.Clone();
        IReadOnlyList<Func<IDispatcher, Task<Error?>>> calls =
        [
            async dispatcher => (await dispatcher.QueryAsync(new GetAgentQuery(workspace, _missing), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.SendAsync(new UpdateAgentCommand(workspace, _missing, new UpdateAgentRequest(), 0), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.SendAsync(new DeleteAgentCommand(workspace, _missing), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.SendAsync(new SetTagsCommand(workspace, _missing, new SetTagsRequest([])), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.QueryAsync(new GetDraftQuery(workspace, _missing), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.SendAsync(new SaveDraftCommand(workspace, _missing, new SaveDraftRequest(canvas), 0), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.QueryAsync(new ValidateDraftQuery(workspace, _missing), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.SendAsync(new PublishAgentCommand(workspace, _missing, new PublishAgentRequest()), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.QueryAsync(new ListVersionsQuery(workspace, _missing), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.QueryAsync(new GetVersionQuery(workspace, _missing, 1), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.SendAsync(new RenameVersionCommand(workspace, _missing, 1, new RenameVersionRequest("x")), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.SendAsync(new RestoreVersionCommand(workspace, _missing, 1), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.SendAsync(new DeleteVersionCommand(workspace, _missing, 1), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.QueryAsync(new ExportAgentQuery(workspace, _missing), default)).ErrorOrNull(),
        ];

        foreach (var call in calls)
        {
            var error = await DispatchAsync(workspace, fixture.OwnerUser, call);
            error.Should().NotBeNull();
            error!.Code.Should().Be(AgentsErrors.AgentNotFound);
        }
    }

    [Fact]
    public async Task Versions_that_are_not_there__answer_not_found()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, _) = await AgentsHost.AgentAsync(owner);
        var workspace = WorkspaceId.Parse(fixture.Team);
        var id = AgentId.Parse(agent);

        foreach (var call in new Func<IDispatcher, Task<Error?>>[]
        {
            async dispatcher => (await dispatcher.SendAsync(new RenameVersionCommand(workspace, id, 7, new RenameVersionRequest("x")), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.SendAsync(new RestoreVersionCommand(workspace, id, 7), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.SendAsync(new DeleteVersionCommand(workspace, id, 7), default)).ErrorOrNull(),
        })
        {
            (await DispatchAsync(workspace, fixture.OwnerUser, call))!.Code.Should().Be(AgentsErrors.VersionNotFound);
        }
    }

    [Fact]
    public async Task Creating__publishing_and_importing_without_a_user__are_refused()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, _) = await AgentsHost.AgentAsync(owner);
        var workspace = WorkspaceId.Parse(fixture.Team);
        var export = new AgentExport(AgentExport.CurrentFormat, "Imported", null, [], JsonDocument.Parse(Canvases.Agent()).RootElement.Clone(), new AgentExportResources([], [], [], []));

        foreach (var call in new Func<IDispatcher, Task<Error?>>[]
        {
            async dispatcher => (await dispatcher.SendAsync(new CreateAgentCommand(workspace, new CreateAgentRequest("No user")), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.SendAsync(new PublishAgentCommand(workspace, AgentId.Parse(agent), new PublishAgentRequest()), default)).ErrorOrNull(),
            async dispatcher => (await dispatcher.SendAsync(new ImportAgentCommand(workspace, export), default)).ErrorOrNull(),
        })
        {
            (await DispatchAsync(workspace, user: null, call))!.Code.Should().Be(PermissionErrorCodes.Forbidden);
        }
    }

    [Fact]
    public async Task The_definition_source__finds_nothing_for_an_id_that_is_not_an_agents()
    {
        var source = fixture.Host.App.Services.GetServices<IRunDefinitionSource>().Single(candidate => candidate.Kind == RunKind.Agent);

        var found = await source.FindAsync(new WorkflowRef("not-an-agent", new string('0', 64), RunKind.Agent), WorkspaceId.Parse(fixture.Team), TestContext.Current.CancellationToken);

        found.Should().BeNull();
    }

    [Fact]
    public async Task A_route_with_an_id_that_is_not_an_agents__answers_404()
    {
        using var owner = await fixture.OwnerAsync();

        var (status, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, "api/v1/agents/not-an-agent");

        status.Should().Be(HttpStatusCode.NotFound);
    }

    private async Task<Error?> DispatchAsync(WorkspaceId workspace, UserId? user, Func<IDispatcher, Task<Error?>> call)
    {
        using (WorkspaceScope.Begin(workspace, user, user is null ? null : WorkspaceRole.Owner))
        {
            await using var scope = fixture.Host.App.Services.CreateAsyncScope();
            return await call(scope.ServiceProvider.GetRequiredService<IDispatcher>());
        }
    }
}

internal static class ResultTestExtensions
{
    public static Error? ErrorOrNull<T>(this Result<T> result) => result.IsFailure ? result.Error : null;
}
