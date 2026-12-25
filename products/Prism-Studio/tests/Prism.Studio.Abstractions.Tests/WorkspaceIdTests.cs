using System.Text.Json;
using Microsoft.Extensions.Time.Testing;

namespace Prism.Studio.Abstractions.Tests;

public sealed class WorkspaceIdTests
{
    [Theory]
    [InlineData("acme")]
    [InlineData("acme-support")]
    [InlineData("a1b2")]
    [InlineData("team-42-eu")]
    public void A_slug_is_a_workspace_identifier(string slug) => new WorkspaceId(slug).Value.Should().Be(slug);

    [Theory]
    [InlineData("default")]
    [InlineData("0")]
    [InlineData("ab")]
    [InlineData("Acme")]
    [InlineData("1acme")]
    [InlineData("acme--x")]
    [InlineData("acme-")]
    [InlineData("-acme")]
    [InlineData("acme_x")]
    [InlineData("")]
    [InlineData(null)]
    public void Other_texts_are_refused(string? text)
    {
        WorkspaceId.IsValid(text).Should().BeFalse();
        WorkspaceId.TryParse(text, out var id).Should().BeFalse();
        id.IsEmpty.Should().BeTrue();
        FluentActions.Invoking(() => new WorkspaceId(text!)).Should().Throw<FormatException>();
    }

    [Fact]
    public void Forty_characters_are_the_most() =>
        (WorkspaceId.IsValid("a" + new string('b', 39)), WorkspaceId.IsValid("a" + new string('b', 40))).Should().Be((true, false));

    [Fact]
    public void It_is_written_as_its_slug()
    {
        var json = JsonSerializer.Serialize(new { Workspace = new WorkspaceId("acme") });
        json.Should().Be("{\"Workspace\":\"acme\"}");
        JsonSerializer.Deserialize<WorkspaceId>("\"acme\"").Should().Be(new WorkspaceId("acme"));
        FluentActions.Invoking(() => JsonSerializer.Deserialize<WorkspaceId>("\"default\"")).Should().Throw<JsonException>();
    }

    [Fact]
    public void Equal_slugs_are_equal_workspaces() => new WorkspaceId("acme").Should().Be(new WorkspaceId("acme"));
}

public sealed class RunIdTests
{
    [Fact]
    public void A_new_run_identifier_is_time_ordered()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero));
        var first = RunId.New(time);
        time.Advance(TimeSpan.FromMilliseconds(5));
        var second = RunId.New(time);
        string.CompareOrdinal(first.Value, second.Value).Should().BeNegative();
        first.Value.Should().StartWith("run_").And.HaveLength(36);
    }

    [Fact]
    public void An_empty_or_overlong_identifier_is_refused()
    {
        FluentActions.Invoking(() => new RunId(" ")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => new RunId(new string('x', 129))).Should().Throw<ArgumentException>();
    }
}

public sealed class EmptyIdentifierTests
{
    [Fact]
    public void The_default_workspace_and_run_identify_nothing_and_print_as_empty()
    {
        default(WorkspaceId).IsEmpty.Should().BeTrue();
        default(WorkspaceId).ToString().Should().BeEmpty();
        default(RunId).ToString().Should().BeEmpty();
        new WorkspaceId("acme").ToString().Should().Be("acme");
        new RunId("run_1").ToString().Should().Be("run_1");
    }

    [Fact]
    public void A_null_time_provider_is_refused() =>
        FluentActions.Invoking(() => RunId.New(null!)).Should().Throw<ArgumentNullException>();

    [Fact]
    public void The_json_converter_refuses_a_null_writer() =>
        FluentActions.Invoking(() => new WorkspaceIdJsonConverter().Write(null!, new WorkspaceId("acme"), new System.Text.Json.JsonSerializerOptions()))
            .Should().Throw<ArgumentNullException>();

    [Fact]
    public void A_json_value_that_is_not_a_string_is_refused() =>
        FluentActions.Invoking(() => System.Text.Json.JsonSerializer.Deserialize<WorkspaceId>("42")).Should().Throw<Exception>();
}
