using PrismRag.Abstractions.Access;
using System.Linq.Expressions;
using PrismRag.Agents.Application;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.Identity.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Tests;

/// <summary>
/// Who sees an agent and who makes a tool credential (FR-ID-024, FR-TOOL-004): the agents granted to the caller are
/// matched by their ids, an id that is not an agent's is passed over; and a credential is made by a user only.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AgentAccessTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static Agent Agent(string name) =>
        PrismRag.Agents.Domain.Agent.Create(AgentId.New(), WorkspaceId.New(), UserId.New(), name, null, SharingScope.Private, null, Canvases.Draft(Canvases.Agent()), _now).Value;

    [Fact]
    public async Task The_readable_agents__are_those_whose_ids_the_grants_name__and_an_id_that_is_not_an_agents_matches_none()
    {
        var granted = Agent("Granted");
        var other = Agent("Other");
        var permissions = new Grants([granted.Id.ToString(), "not-an-agent", string.Empty]);

        var readable = await AgentGrants.ReadableAsync(permissions, new[] { granted, other }.AsQueryable(), TestContext.Current.CancellationToken);

        readable.Should().ContainSingle().Which.Name.Should().Be("Granted");
        permissions.Kind.Should().Be(AgentsResources.Agent);
    }

    [Fact]
    public async Task A_tool_credential__is_made_by_a_user__once_its_name_kind_and_value_are_valid()
    {
        var credentials = new ToolCredentials(null!, new NoUser(), null!, TimeProvider.System);

        var refused = await credentials.CreateAsync(WorkspaceId.New(), new CreateToolCredentialRequest("crm", "api-key", "placeholder-value"), TestContext.Current.CancellationToken);

        refused.IsFailure.Should().BeTrue();
        refused.Error.Kind.Should().Be(ErrorKind.Forbidden);
    }

    [Fact]
    public async Task A_schedule__is_made_by_a_user_in_a_workspace__and_one_that_cannot_be_read_never_runs_again()
    {
        var schedules = new AgentSchedules(null!, new NoUser(), TimeProvider.System);
        var unreadable = new AgentSchedule(Guid.CreateVersion7(), WorkspaceId.New(), AgentId.New(), UserId.New(), _now);
        unreadable.Set("not a cron", "UTC", null, null, MissedRunPolicies.Skip, enabled: true, next: null, _now);

        var refused = await schedules.CreateAsync(AgentId.New(), new AgentScheduleRequest("0 9 * * *"), TestContext.Current.CancellationToken);

        refused.Error.Kind.Should().Be(ErrorKind.Forbidden);
        AgentSchedules.NextAfter(unreadable, _now).Should().BeNull();
        ((ValidationError)AgentSchedules.Parse(null, null).Error).Errors.Keys.Should().Equal("cron");
    }

    // A caller who is no user, such as the system.
    private sealed class NoUser : IWorkspaceContext
    {
        public WorkspaceId? Current => null;

        public UserId? User => null;

        public WorkspaceRole? Role => null;

        public bool IsSystem => true;
    }

    // A caller who holds grants on the ids given: the list keeps what the module's test of those ids keeps.
    private sealed class Grants(IReadOnlyCollection<string> ids) : IPermissionService
    {
        public string? Kind { get; private set; }

        public ValueTask<IQueryable<T>> FilterReadableAsync<T>(IQueryable<T> source, string kind, Func<IReadOnlyCollection<string>, Expression<Func<T, bool>>> granted, CancellationToken cancellationToken)
            where T : class, IShareable
        {
            Kind = kind;
            return ValueTask.FromResult(source.Where(granted(ids)));
        }

        public ValueTask<PermissionDecision> DecideAsync(Permission permission, ResourceRef resource, string? scope, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<bool> CanAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<Result> EnsureAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken) => throw new NotSupportedException();

        public IQueryable<T> FilterReadable<T>(IQueryable<T> source)
            where T : class, IShareable => throw new NotSupportedException();
    }
}
