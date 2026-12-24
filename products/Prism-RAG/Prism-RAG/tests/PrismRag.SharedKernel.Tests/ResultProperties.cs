using CsCheck;

namespace PrismRag.SharedKernel.Tests;

/// <summary>Laws that must hold for every result, checked against generated values.</summary>
public class ResultProperties
{
    private static readonly Error _odd = Error.Validation("number.odd", "The number is odd.");
    private static readonly Error _multipleOfFive = Error.Conflict("number.multiple_of_five", "The number is a multiple of five.");
    private static readonly Error _generated = Error.NotFound("number.missing", "There is no number.");

    private static readonly Gen<Result<int>> _results = Gen.Int[-1000, 1000]
        .Select(Gen.Bool, (value, succeeded) => succeeded ? Result.Success(value) : Result.Failure<int>(_generated));

    [Fact]
    public void Map__with_the_identity_function__returns_an_equal_result()
    {
        _results.Sample(result => result.Map(value => value) == result);
    }

    [Fact]
    public void Bind__is_associative()
    {
        static Result<int> Increment(int value) => value % 2 == 0 ? Result.Success(value + 1) : Result.Failure<int>(_odd);
        static Result<int> Double(int value) => value % 5 == 0 ? Result.Failure<int>(_multipleOfFive) : Result.Success(value * 2);

        _results.Sample(result =>
            result.Bind(Increment).Bind(Double) == result.Bind(value => Increment(value).Bind(Double)));
    }

    [Fact]
    public void Bind__with_the_success_factory__returns_an_equal_result()
    {
        _results.Sample(result => result.Bind(Result.Success) == result);
    }
}
