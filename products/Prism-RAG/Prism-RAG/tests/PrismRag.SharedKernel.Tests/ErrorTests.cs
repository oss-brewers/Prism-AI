namespace PrismRag.SharedKernel.Tests;

public class ErrorTests
{
    public static TheoryData<Func<string, string, Error>, ErrorKind> Factories => new()
    {
        { Error.Validation, ErrorKind.Validation },
        { Error.Unauthenticated, ErrorKind.Unauthenticated },
        { Error.Forbidden, ErrorKind.Forbidden },
        { Error.NotFound, ErrorKind.NotFound },
        { Error.Conflict, ErrorKind.Conflict },
        { Error.PreconditionFailed, ErrorKind.PreconditionFailed },
        { Error.PayloadTooLarge, ErrorKind.PayloadTooLarge },
        { Error.Unprocessable, ErrorKind.Unprocessable },
        { Error.RateLimited, ErrorKind.RateLimited },
        { Error.NotImplemented, ErrorKind.NotImplemented },
        { Error.DependencyFailed, ErrorKind.DependencyFailed },
        { Error.Gone, ErrorKind.Gone },
        { Error.Unexpected, ErrorKind.Unexpected },
    };

    [Theory]
    [MemberData(nameof(Factories))]
    public void Factory__for_each_kind__sets_the_kind_code_and_message(Func<string, string, Error> factory, ErrorKind kind)
    {
        var error = factory("some.code", "Something happened.");

        error.Kind.Should().Be(kind);
        error.Code.Should().Be("some.code");
        error.Message.Should().Be("Something happened.");
        error.Metadata.Should().BeEmpty();
    }

    [Fact]
    public void Constructor__with_a_blank_code_or_a_null_message__throws()
    {
        var blankCode = () => new Error(" ", ErrorKind.Validation, "message");
        var nullMessage = () => new Error("code", ErrorKind.Validation, null!);

        blankCode.Should().Throw<ArgumentException>();
        nullMessage.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Metadata__passed_to_the_constructor__is_copied_not_shared()
    {
        var source = new Dictionary<string, object?> { ["id"] = "ds_1" };

        var error = new Error("dataset.not_found", ErrorKind.NotFound, "Missing.", source);
        source["id"] = "changed";
        source["extra"] = true;

        error.Metadata.Should().ContainSingle().Which.Value.Should().Be("ds_1");
    }

    [Fact]
    public void WithMetadata__returns_a_copy_and_leaves_the_original_unchanged()
    {
        var original = Error.NotFound("dataset.not_found", "Missing.");

        var first = original.WithMetadata("id", "ds_1");
        var replaced = first.WithMetadata("id", "ds_2").WithMetadata("attempt", 2);

        original.Metadata.Should().BeEmpty();
        first.Metadata["id"].Should().Be("ds_1");
        replaced.Metadata["id"].Should().Be("ds_2");
        replaced.Metadata["attempt"].Should().Be(2);
        replaced.Code.Should().Be(original.Code);
    }

    [Fact]
    public void WithMetadata__with_a_blank_key__throws()
    {
        var act = () => Error.NotFound("a.b", "m").WithMetadata(" ", 1);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Equality__is_by_value_including_metadata()
    {
        var left = Error.NotFound("dataset.not_found", "Missing.").WithMetadata("id", "ds_1");
        var same = Error.NotFound("dataset.not_found", "Missing.").WithMetadata("id", "ds_1");

        left.Should().Be(same);
        left.GetHashCode().Should().Be(same.GetHashCode());
        left.Should().NotBe(Error.NotFound("dataset.not_found", "Missing."));
        left.Should().NotBe(same.WithMetadata("id", "ds_2"));
        left.Should().NotBe(same.WithMetadata("other", null));
        left.Should().NotBe(Error.NotFound("dataset.not_found", "Missing.").WithMetadata("key", "ds_1"));
        left.Should().NotBe(Error.NotFound("document.not_found", "Missing.").WithMetadata("id", "ds_1"));
        left.Should().NotBe(Error.Conflict("dataset.not_found", "Missing.").WithMetadata("id", "ds_1"));
        left.Should().NotBe(Error.NotFound("dataset.not_found", "Other.").WithMetadata("id", "ds_1"));
        left.Equals(null).Should().BeFalse();
    }

    [Fact]
    public void ValidationError__groups_messages_by_field_in_the_order_reported()
    {
        var error = new ValidationError(
        [
            new("name", "A value is required."),
            new("limit", "The limit must be positive."),
            new("name", "The name is too long."),
        ]);

        error.Kind.Should().Be(ErrorKind.Validation);
        error.Code.Should().Be(ValidationError.DefaultCode);
        error.Errors.Keys.Should().Equal("name", "limit");
        error.Errors["name"].Should().Equal("A value is required.", "The name is too long.");
        error.Errors["limit"].Should().Equal("The limit must be positive.");
    }

    [Fact]
    public void ValidationError__for_one_field__carries_that_field()
    {
        var error = new ValidationError("name", "A value is required.");

        error.Errors.Should().ContainSingle().Which.Key.Should().Be("name");
    }

    [Fact]
    public void ValidationError__equality_is_by_value_including_the_field_messages()
    {
        var left = new ValidationError("name", "A value is required.");

        left.Should().Be(new ValidationError("name", "A value is required."));
        left.GetHashCode().Should().Be(new ValidationError("name", "A value is required.").GetHashCode());
        left.Should().NotBe(new ValidationError("name", "Another message."));
        left.Should().NotBe(new ValidationError("title", "A value is required."));
        left.Should().NotBe(new ValidationError([new("name", "A value is required."), new("title", "A value is required.")]));
        left.Should().NotBe(Error.Validation(ValidationError.DefaultCode, "One or more values are not valid."));
        left.Equals(null).Should().BeFalse();
    }

    [Fact]
    public void ValidationError__keeps_its_type_when_metadata_is_added()
    {
        var error = new ValidationError("name", "A value is required.").WithMetadata("attempt", 1);

        error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("name");
    }
}
