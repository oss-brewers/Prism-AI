namespace PrismRag.SharedKernel.Tests;

public class GuardTests
{
    [Fact]
    public void NotNull__returns_the_value_or_throws_naming_the_argument()
    {
        string? missing = null;

        Guard.NotNull("text").Should().Be("text");
        FluentActions.Invoking(() => Guard.NotNull(missing)).Should().Throw<ArgumentNullException>().WithParameterName(nameof(missing));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NotEmpty__with_a_missing_or_blank_text__throws(string? value)
    {
        FluentActions.Invoking(() => Guard.NotEmpty(value)).Should().Throw<ArgumentException>().WithParameterName(nameof(value));
    }

    [Fact]
    public void NotEmpty__with_content__returns_it()
    {
        Guard.NotEmpty("text").Should().Be("text");
    }

    [Fact]
    public void HasItems__returns_the_collection_or_throws_when_it_is_empty_or_missing()
    {
        IReadOnlyCollection<int> numbers = [1, 2];
        IReadOnlyCollection<int> none = [];
        IReadOnlyCollection<int>? missing = null;

        Guard.HasItems(numbers).Should().BeSameAs(numbers);
        FluentActions.Invoking(() => Guard.HasItems(none)).Should().Throw<ArgumentException>().WithParameterName(nameof(none));
        FluentActions.Invoking(() => Guard.HasItems(missing)).Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    public void InRange__inside_the_inclusive_range__returns_the_value(int value)
    {
        Guard.InRange(value, 1, 10).Should().Be(value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public void InRange__outside_the_range__throws(int value)
    {
        FluentActions.Invoking(() => Guard.InRange(value, 1, 10))
            .Should().Throw<ArgumentOutOfRangeException>().WithParameterName(nameof(value)).WithMessage("*between 1 and 10*");
    }

    [Fact]
    public void MaxLength__returns_the_text_or_throws_when_it_is_too_long_or_missing()
    {
        var tooLong = "abcdef";
        string? missing = null;

        Guard.MaxLength("abc", 3).Should().Be("abc");
        FluentActions.Invoking(() => Guard.MaxLength(tooLong, 5)).Should().Throw<ArgumentException>().WithMessage("*at most 5 characters*");
        FluentActions.Invoking(() => Guard.MaxLength(missing, 5)).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void RequireNotNull__returns_the_value_or_a_validation_failure_for_the_field()
    {
        string? missing = null;

        Guard.RequireNotNull("text", "name").Value.Should().Be("text");
        Guard.RequireNotNull(missing, "name").Error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("name");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void RequireNotEmpty__with_a_missing_or_blank_text__is_a_validation_failure(string? value)
    {
        Guard.RequireNotEmpty(value, "name").Error.Kind.Should().Be(ErrorKind.Validation);
    }

    [Fact]
    public void RequireNotEmpty__with_content__returns_it()
    {
        Guard.RequireNotEmpty("text", "name").Value.Should().Be("text");
    }

    [Fact]
    public void RequireInRange__returns_the_value_or_a_validation_failure()
    {
        Guard.RequireInRange(5, 1, 10, "limit").Value.Should().Be(5);
        Guard.RequireInRange(0, 1, 10, "limit").Error.Should().BeOfType<ValidationError>()
            .Which.Errors["limit"].Should().ContainSingle().Which.Should().Contain("between 1 and 10");
        Guard.RequireInRange(11, 1, 10, "limit").IsFailure.Should().BeTrue();
    }

    [Fact]
    public void RequireMaxLength__returns_the_text_or_a_validation_failure()
    {
        Guard.RequireMaxLength("abc", 3, "name").Value.Should().Be("abc");
        Guard.RequireMaxLength("abcd", 3, "name").Error.Should().BeOfType<ValidationError>()
            .Which.Errors["name"].Should().ContainSingle().Which.Should().Contain("at most 3");
        Guard.RequireMaxLength(null, 3, "name").IsFailure.Should().BeTrue();
    }
}
