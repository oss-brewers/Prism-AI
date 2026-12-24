namespace PrismRag.SharedKernel.Tests;

public class ResultTests
{
    private static readonly Error _notFound = Error.NotFound("dataset.not_found", "The dataset does not exist.");
    private static readonly Error _conflict = Error.Conflict("dataset.name_taken", "The name is taken.");

    [Fact]
    public void Success__with_a_value__exposes_the_value()
    {
        var result = Result.Success(42);

        result.IsSuccess.Should().BeTrue();
        result.IsFailure.Should().BeFalse();
        result.Value.Should().Be(42);
    }

    [Fact]
    public void Failure__with_an_error__exposes_the_error()
    {
        var result = Result.Failure<int>(_notFound);

        result.IsFailure.Should().BeTrue();
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be(_notFound);
    }

    [Fact]
    public void Value__on_a_failure__throws_and_names_the_error_code()
    {
        var result = Result.Failure<int>(_notFound);

        var act = () => result.Value;

        act.Should().Throw<InvalidOperationException>().WithMessage("*dataset.not_found*");
    }

    [Fact]
    public void Error__on_a_success__throws()
    {
        var withValue = () => Result.Success(1).Error;
        var withoutValue = () => Result.Success().Error;

        withValue.Should().Throw<InvalidOperationException>();
        withoutValue.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Default__never_assigned__is_a_failure_and_not_a_success()
    {
        Result<int> typed = default;
        Result untyped = default;

        typed.IsFailure.Should().BeTrue();
        typed.Error.Code.Should().Be("result.uninitialised");
        untyped.IsFailure.Should().BeTrue();
        untyped.Error.Kind.Should().Be(ErrorKind.Unexpected);
    }

    [Fact]
    public void Failure__with_a_null_error__throws()
    {
        var typed = () => Result.Failure<int>(null!);
        var untyped = () => Result.Failure(null!);

        typed.Should().Throw<ArgumentNullException>();
        untyped.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Map__on_a_success__transforms_the_value()
    {
        Result.Success(2).Map(value => value * 10).Value.Should().Be(20);
    }

    [Fact]
    public void Map__on_a_failure__keeps_the_error_and_does_not_call_the_function()
    {
        var called = false;

        var result = Result.Failure<int>(_notFound).Map(value =>
        {
            called = true;
            return value * 10;
        });

        result.Error.Should().Be(_notFound);
        called.Should().BeFalse();
    }

    [Fact]
    public void Bind__on_a_success__continues_with_the_next_operation()
    {
        Result.Success(2).Bind(value => Result.Success($"{value}")).Value.Should().Be("2");
        Result.Success(2).Bind(_ => Result.Failure<string>(_conflict)).Error.Should().Be(_conflict);
    }

    [Fact]
    public void Bind__on_a_failure__short_circuits()
    {
        var called = false;

        var result = Result.Failure<int>(_notFound).Bind(value =>
        {
            called = true;
            return Result.Success(value);
        });

        result.Error.Should().Be(_notFound);
        called.Should().BeFalse();
    }

    [Fact]
    public void Ensure__when_the_predicate_fails__converts_a_success_to_a_failure()
    {
        Result.Success(5).Ensure(value => value > 10, _conflict).Error.Should().Be(_conflict);
        Result.Success(5).Ensure(value => value > 10, value => _conflict.WithMetadata("value", value))
            .Error.Metadata["value"].Should().Be(5);
    }

    [Fact]
    public void Ensure__when_the_predicate_holds_or_the_result_already_failed__returns_the_result_unchanged()
    {
        Result.Success(50).Ensure(value => value > 10, _conflict).Value.Should().Be(50);
        Result.Success(50).Ensure(value => value > 10, _ => _conflict).Value.Should().Be(50);
        Result.Failure<int>(_notFound).Ensure(_ => false, _conflict).Error.Should().Be(_notFound);
        Result.Failure<int>(_notFound).Ensure(_ => false, _ => _conflict).Error.Should().Be(_notFound);
    }

    [Fact]
    public void Match__selects_the_branch_for_the_outcome()
    {
        Result.Success(3).Match(value => $"ok {value}", error => error.Code).Should().Be("ok 3");
        Result.Failure<int>(_notFound).Match(value => $"ok {value}", error => error.Code).Should().Be("dataset.not_found");
        Result.Success().Match(() => "ok", error => error.Code).Should().Be("ok");
        Result.Failure(_conflict).Match(() => "ok", error => error.Code).Should().Be("dataset.name_taken");
    }

    [Fact]
    public void Implicit_conversions__from_a_value_and_from_an_error__produce_the_matching_result()
    {
        Result<string> fromValue = "text";
        Result<string> fromError = _notFound;
        Result untypedFromError = _notFound;

        fromValue.Value.Should().Be("text");
        fromError.Error.Should().Be(_notFound);
        untypedFromError.Error.Should().Be(_notFound);
    }

    [Fact]
    public async Task MapAsync_and_BindAsync__on_a_result__await_the_function_only_on_success()
    {
        var mapped = await Result.Success(2).MapAsync(value => Task.FromResult(value + 1));
        var bound = await Result.Success(2).BindAsync(value => Task.FromResult(Result.Success(value * 2)));
        var mappedFailure = await Result.Failure<int>(_notFound).MapAsync(value => Task.FromResult(value + 1));
        var boundFailure = await Result.Failure<int>(_notFound).BindAsync(value => Task.FromResult(Result.Success(value)));

        mapped.Value.Should().Be(3);
        bound.Value.Should().Be(4);
        mappedFailure.Error.Should().Be(_notFound);
        boundFailure.Error.Should().Be(_notFound);
    }

    [Fact]
    public async Task Task_extensions__chain_from_a_result_that_is_still_being_awaited()
    {
        var pending = Task.FromResult(Result.Success(2));

        var mapped = await pending.MapAsync(value => value + 1);
        var bound = await pending.BindAsync(value => Result.Success(value * 2));
        var boundAsync = await pending.BindAsync(value => Task.FromResult(Result.Success(value * 3)));
        var matched = await pending.MatchAsync(value => $"{value}", error => error.Code);
        var failed = await Task.FromResult(Result.Failure<int>(_notFound)).BindAsync(value => Result.Success(value));

        mapped.Value.Should().Be(3);
        bound.Value.Should().Be(4);
        boundAsync.Value.Should().Be(6);
        matched.Should().Be("2");
        failed.Error.Should().Be(_notFound);
    }

    [Fact]
    public async Task Task_extensions__with_a_null_task__throw()
    {
        Task<Result<int>> missing = null!;

        await FluentActions.Awaiting(() => missing.MapAsync(value => value)).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => missing.BindAsync(value => Result.Success(value))).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => missing.BindAsync(value => Task.FromResult(Result.Success(value)))).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => missing.MatchAsync(value => value, _ => 0)).Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public void ToResult__drops_the_value_and_keeps_the_outcome()
    {
        Result.Success(1).ToResult().IsSuccess.Should().BeTrue();
        Result.Failure<int>(_notFound).ToResult().Error.Should().Be(_notFound);
    }

    [Fact]
    public void Equality__compares_the_outcome_and_its_value_or_error()
    {
        (Result.Success(1) == Result.Success(1)).Should().BeTrue();
        (Result.Success(1) != Result.Success(2)).Should().BeTrue();
        (Result.Failure<int>(_notFound) == Result.Failure<int>(_notFound)).Should().BeTrue();
        (Result.Failure<int>(_notFound) == Result.Failure<int>(_conflict)).Should().BeFalse();
        (Result.Success(1) == Result.Failure<int>(_notFound)).Should().BeFalse();
        Result.Success(1).Equals((object)Result.Success(1)).Should().BeTrue();
        Result.Success(1).Equals("other").Should().BeFalse();
        Result.Success(1).GetHashCode().Should().Be(Result.Success(1).GetHashCode());
        Result.Failure<int>(_notFound).GetHashCode().Should().Be(Result.Failure<int>(_notFound).GetHashCode());

        (Result.Success() == Result.Success()).Should().BeTrue();
        (Result.Success() != Result.Failure(_notFound)).Should().BeTrue();
        (Result.Failure(_notFound) == Result.Failure(_notFound)).Should().BeTrue();
        Result.Success().Equals((object)Result.Success()).Should().BeTrue();
        Result.Success().Equals("other").Should().BeFalse();
        Result.Success().GetHashCode().Should().Be(Result.Success().GetHashCode());
        Result.Failure(_notFound).GetHashCode().Should().Be(Result.Failure(_notFound).GetHashCode());
    }

    [Fact]
    public void ToString__names_the_outcome()
    {
        Result.Success(7).ToString().Should().Be("Success(7)");
        Result.Failure<int>(_notFound).ToString().Should().Be("Failure(dataset.not_found)");
        Result.Success().ToString().Should().Be("Success");
        Result.Failure(_conflict).ToString().Should().Be("Failure(dataset.name_taken)");
    }
}
