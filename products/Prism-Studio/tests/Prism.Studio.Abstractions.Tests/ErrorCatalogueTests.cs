using System.Reflection;
using System.Text.RegularExpressions;

namespace Prism.Studio.Abstractions.Tests;

/// <summary>T1.1, STU-API-3: every code of the catalogue is unique, well formed, and has a kind and a retryable flag.</summary>
public sealed partial class ErrorCatalogueTests
{
    private static IReadOnlyList<string> Constants() =>
        typeof(StudioErrors).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToList();

    // studio.<area>.<reason>; L09, section 6, names two codes of two parts, studio.not_found and studio.rate_limited, which are kept as published.
    [GeneratedRegex("^studio\\.[a-z]+(_[a-z]+)*(\\.[a-z]+(_[a-z]+)*)?$")]
    private static partial Regex CodePattern();

    [Fact]
    public void Every_code_is_unique_and_follows_the_pattern()
    {
        var codes = Constants();
        codes.Should().OnlyHaveUniqueItems().And.OnlyContain(c => CodePattern().IsMatch(c));
        codes.Where(c => c.Count(ch => ch == '.') == 1).Should().BeEquivalentTo(["studio.not_found", "studio.rate_limited"]);
    }

    [Fact]
    public void Every_code_is_in_the_catalogue_with_a_kind() =>
        Constants().Should().BeEquivalentTo(StudioErrors.Catalogue.Keys);

    [Fact]
    public void An_error_of_the_catalogue_carries_its_kind_and_retryable_flag()
    {
        var error = StudioErrors.Create(StudioErrors.PlaneUnavailable, "The agent plane did not answer.");
        error.Kind.Should().Be(ErrorKind.Unavailable);
        error.Retryable.Should().BeTrue();
        StudioErrors.Create(StudioErrors.DesignInvalid, "x").Retryable.Should().BeFalse();
        FluentActions.Invoking(() => StudioErrors.Create("studio.made.up", "x")).Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(ErrorKind.Validation, 400)]
    [InlineData(ErrorKind.Unauthenticated, 401)]
    [InlineData(ErrorKind.Forbidden, 403)]
    [InlineData(ErrorKind.NotFound, 404)]
    [InlineData(ErrorKind.Conflict, 409)]
    [InlineData(ErrorKind.PreconditionFailed, 412)]
    [InlineData(ErrorKind.TooLarge, 413)]
    [InlineData(ErrorKind.Unprocessable, 422)]
    [InlineData(ErrorKind.Locked, 423)]
    [InlineData(ErrorKind.Limit, 429)]
    [InlineData(ErrorKind.Unexpected, 500)]
    [InlineData(ErrorKind.NotSupported, 501)]
    [InlineData(ErrorKind.Unavailable, 503)]
    public void Each_kind_is_one_status(ErrorKind kind, int status) => StudioErrors.StatusOf(kind).Should().Be(status);

    [Fact]
    public void The_status_of_each_code_is_the_one_L09_gives_it()
    {
        StudioErrors.StatusOf(StudioErrors.Catalogue[StudioErrors.DesignLocked].Kind).Should().Be(423);
        StudioErrors.StatusOf(StudioErrors.Catalogue[StudioErrors.PublishArtefactCollision].Kind).Should().Be(500);
        StudioErrors.StatusOf(StudioErrors.Catalogue[StudioErrors.PlaneUnsupported].Kind).Should().Be(501);
        StudioErrors.StatusOf(StudioErrors.Catalogue[StudioErrors.InboxNotAssigned].Kind).Should().Be(403);
        StudioErrors.StatusOf(StudioErrors.Catalogue[StudioErrors.WebhookSignature].Kind).Should().Be(401);
    }
}

public sealed class ResultTests
{
    [Fact]
    public void A_result_is_a_value_or_an_error()
    {
        Result<int> ok = 3;
        ok.IsSuccess.Should().BeTrue();
        ok.Value.Should().Be(3);
        ok.Error.Should().BeNull();

        Result<int> failed = new Error("studio.not_found", "No.", ErrorKind.NotFound);
        failed.IsFailure.Should().BeTrue();
        FluentActions.Invoking(() => failed.Value).Should().Throw<InvalidOperationException>().WithMessage("*studio.not_found*");
        Result.Failure<int>(failed.Error!).Should().Be(failed);
        Result.Success(3).Should().Be(ok);
        (ok == Result.Success(3)).Should().BeTrue();
        (ok != failed).Should().BeTrue();
        ok.Equals((object)ok).Should().BeTrue();
        ok.GetHashCode().Should().Be(Result.Success(3).GetHashCode());
        FluentActions.Invoking(() => Result.Failure<int>(null!)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void A_principal_takes_the_permissions_of_the_component_being_called()
    {
        var principal = new Principal(new WorkspaceId("acme"), "user:1", PrincipalKind.User) { Groups = ["g"] };
        var withPermissions = principal.WithPermissions(["runs.start", "runs.read"]);
        withPermissions.Permissions.Should().BeEquivalentTo(["runs.start", "runs.read"]);
        principal.Permissions.Should().BeEmpty();
        withPermissions.Groups.Should().Equal("g");
    }

    [Fact]
    public void Identifiers_are_time_ordered_and_print_without_hyphens()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero));
        var first = DesignId.New(time);
        time.Advance(TimeSpan.FromMilliseconds(2));
        var second = DesignId.New(time);
        string.CompareOrdinal(first.ToString(), second.ToString()).Should().BeNegative();
        first.ToString().Should().HaveLength(32).And.NotContain("-");
        SolutionId.New(time).ToString().Should().HaveLength(32);
        DesignVersionId.New(time).ToString().Should().HaveLength(32);
        AppId.New(time).ToString().Should().HaveLength(32);
        SessionId.New(time).ToString().Should().HaveLength(32);
        FluentActions.Invoking(() => AppId.New(null!)).Should().Throw<ArgumentNullException>();
    }
}
