using Microsoft.Extensions.Time.Testing;

namespace Prism.Studio.Kernel.Tests;

public class EnumerationTests
{
    [Theory]
    [InlineData("private", SharingScope.Private)]
    [InlineData("workspace", SharingScope.Workspace)]
    [InlineData(" Workspace ", SharingScope.Workspace)]
    [InlineData("PRIVATE", SharingScope.Private)]
    public void SharingScope__parses_its_names_ignoring_case_and_white_space(string text, SharingScope expected)
    {
        SharingScopes.TryParse(text, out var scope).Should().BeTrue();
        scope.Should().Be(expected);
        SharingScopes.Parse(text).Value.Should().Be(expected);
        SharingScopes.TryParse(expected.ToWireName(), out var roundTripped).Should().BeTrue();
        roundTripped.Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("public")]
    public void SharingScope__rejects_unknown_names(string? text)
    {
        SharingScopes.TryParse(text, out _).Should().BeFalse();
        SharingScopes.Parse(text, "scope").Error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("scope");
    }

    [Fact]
    public void SharingScope__defaults_to_private_and_rejects_undefined_values()
    {
        default(SharingScope).Should().Be(SharingScope.Private);
        FluentActions.Invoking(() => ((SharingScope)99).ToWireName()).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [InlineData("viewer", WorkspaceRole.Viewer)]
    [InlineData("builder", WorkspaceRole.Builder)]
    [InlineData("editor", WorkspaceRole.Builder)]
    [InlineData("Admin", WorkspaceRole.Admin)]
    [InlineData(" OWNER ", WorkspaceRole.Owner)]
    public void WorkspaceRole__parses_its_names_ignoring_case_and_white_space(string text, WorkspaceRole expected)
    {
        WorkspaceRoles.TryParse(text, out var role).Should().BeTrue();
        role.Should().Be(expected);
        WorkspaceRoles.Parse(text).Value.Should().Be(expected);
        WorkspaceRoles.TryParse(expected.ToWireName(), out var roundTripped).Should().BeTrue();
        roundTripped.Should().Be(expected);
    }

    [Theory]
    [InlineData("role:builder", "group:role:builder")]
    [InlineData("role:editor", "group:role:builder")]
    [InlineData("role:Admin", "group:role:admin")]
    [InlineData("role:chief", "group:role:chief")]
    [InlineData("group:finance", "group:finance")]
    [InlineData("user:dana", "user:dana")]
    public void WorkspaceRole__an_assignee_role_is_the_group_its_members_carry(string assignee, string expected)
    {
        WorkspaceRoles.ToComponentAssignee(assignee).Should().Be(expected);
        WorkspaceRole.Owner.ToGroup().Should().Be("role:owner");
        WorkspaceRole.Builder.ToGroup().Should().StartWith(WorkspaceRoles.GroupPrefix);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("superuser")]
    public void WorkspaceRole__rejects_unknown_names(string? text)
    {
        WorkspaceRoles.TryParse(text, out _).Should().BeFalse();
        WorkspaceRoles.Parse(text).Error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("role");
    }

    [Fact]
    public void WorkspaceRole__is_ordered_by_privilege_and_defaults_to_the_least()
    {
        default(WorkspaceRole).Should().Be(WorkspaceRole.Viewer);
        WorkspaceRole.Owner.IsAtLeast(WorkspaceRole.Admin).Should().BeTrue();
        WorkspaceRole.Builder.IsAtLeast(WorkspaceRole.Builder).Should().BeTrue();
        WorkspaceRole.Viewer.IsAtLeast(WorkspaceRole.Builder).Should().BeFalse();
        FluentActions.Invoking(() => ((WorkspaceRole)99).ToWireName()).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void ErrorKind__defaults_to_unexpected()
    {
        default(ErrorKind).Should().Be(ErrorKind.Unexpected);
    }

    [Fact]
    public void SystemClock__reads_the_time_from_its_provider()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 24, 8, 0, 0, TimeSpan.Zero));
        IClock clock = new SystemClock(time);

        clock.UtcNow.Should().Be(time.GetUtcNow());
        time.Advance(TimeSpan.FromHours(1));
        clock.UtcNow.Should().Be(new DateTimeOffset(2026, 11, 24, 9, 0, 0, TimeSpan.Zero));
    }
}
