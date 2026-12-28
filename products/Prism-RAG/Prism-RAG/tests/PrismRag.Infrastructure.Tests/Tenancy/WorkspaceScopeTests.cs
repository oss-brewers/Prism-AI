using Microsoft.Extensions.Time.Testing;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Infrastructure.Tests.Tenancy;

[Trait("Category", "Unit")]
public sealed class WorkspaceScopeTests
{
    private readonly TenantId _a = TenantId.New();
    private readonly TenantId _b = TenantId.New();
    private readonly WorkspaceContext _context = new();

    [Fact]
    public void Scope__none__current_is_null()
    {
        _context.Current.Should().BeNull();
        _context.User.Should().BeNull();
        _context.Role.Should().BeNull();
        _context.IsSystem.Should().BeFalse();
    }

    [Fact]
    public async Task Scope__open__flows_across_awaits()
    {
        var user = TestSubjects.New();
        using (WorkspaceScope.Begin(_a, user, WorkspaceRole.Editor))
        {
            await Task.Yield();
            await Task.Delay(1, TestContext.Current.CancellationToken);

            _context.Current.Should().Be(_a);
            _context.User.Should().Be(user);
            _context.Role.Should().Be(WorkspaceRole.Editor);
        }
    }

    [Fact]
    public void Scope__nested_same_workspace__is_allowed_and_keeps_user_and_role()
    {
        var user = TestSubjects.New();
        using var outer = WorkspaceScope.Begin(_a, user, WorkspaceRole.Owner);

        using (WorkspaceScope.Begin(_a))
        {
            _context.Current.Should().Be(_a);
            _context.User.Should().Be(user);
            _context.Role.Should().Be(WorkspaceRole.Owner);
        }
    }

    [Fact]
    public void Scope__nested_different_workspace__throws()
    {
        using var outer = WorkspaceScope.Begin(_a);

        var act = () => WorkspaceScope.Begin(_b);

        act.Should().Throw<InvalidOperationException>().WithMessage("*cannot be opened inside it*system scope*");
        _context.Current.Should().Be(_a);
    }

    [Fact]
    public void Scope__disposed__restores_the_previous_one()
    {
        using (WorkspaceScope.Begin(_a))
        {
            var inner = WorkspaceScope.Begin(_a, TestSubjects.New());
            inner.Dispose();
            inner.Dispose();

            _context.User.Should().BeNull();
        }

        _context.Current.Should().BeNull();
    }

    [Fact]
    public void Scope__disposed_out_of_order__throws()
    {
        var outer = WorkspaceScope.Begin(_a);
        var inner = WorkspaceScope.Begin(_a);

        var act = () => outer.Dispose();

        act.Should().Throw<InvalidOperationException>().WithMessage("*reverse order*");
        inner.Dispose();
        outer.Dispose();
        _context.Current.Should().BeNull();
    }

    [Fact]
    public void Scope__empty_workspace__is_refused()
    {
        var act = () => WorkspaceScope.Begin(default);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void SystemScope__open__crosses_workspaces_and_is_audited()
    {
        var auditor = new RecordingAuditor();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
        var user = TestSubjects.New();
        using var outer = WorkspaceScope.Begin(_a, user);

        using (new SystemScope(auditor, clock).Begin("nightly purge"))
        {
            _context.IsSystem.Should().BeTrue();
            WorkspaceScope.SystemReason.Should().Be("nightly purge");
            _context.Current.Should().Be(_a, "the workspace stays known for stamping");
            using (WorkspaceScope.Begin(_b))
            {
                _context.Current.Should().Be(_b);
                _context.IsSystem.Should().BeFalse("a workspace scope inside a system scope narrows the work again");
            }
        }

        _context.IsSystem.Should().BeFalse();
        auditor.Records.Should().ContainSingle().Which.Should().Be(("nightly purge", (TenantId?)_a, (string?)user, clock.GetUtcNow()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void SystemScope__no_reason__is_refused(string reason)
    {
        var auditor = new RecordingAuditor();

        var act = () => new SystemScope(auditor, TimeProvider.System).Begin(reason);

        act.Should().Throw<ArgumentException>();
        auditor.Records.Should().BeEmpty();
    }

    [Fact]
    public void LoggingAuditor__opening__does_not_throw() =>
        new LoggingSystemScopeAuditor(Microsoft.Extensions.Logging.Abstractions.NullLogger<LoggingSystemScopeAuditor>.Instance)
            .Opened("reason", _a, null, TimeProvider.System.GetUtcNow());

    private sealed class RecordingAuditor : ISystemScopeAuditor
    {
        public List<(string Reason, TenantId? Workspace, string? User, DateTimeOffset At)> Records { get; } = [];

        public void Opened(string reason, TenantId? workspace, string? user, DateTimeOffset at) => Records.Add((reason, workspace, user, at));
    }
}
