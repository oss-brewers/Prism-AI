using System.Net;
using System.Text;
using System.Text.Json;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>T10.1: Prism-RAG's answers read as Studio's errors (L06, section 4): each status of a refusal becomes the kind of error it says, with
/// Prism-RAG's code, detail or title, its fields and whether it may be tried again; a body that is not a problem leaves the status to decide; a success
/// without a body reads as nothing.</summary>
[Trait("Category", "Unit")]
public sealed class ContextProblemTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpResponseMessage Answer(HttpStatusCode status, string? body = null) =>
        new(status) { Content = new StringContent(body ?? string.Empty, Encoding.UTF8, "application/problem+json") };

    public static TheoryData<int, ErrorKind> Kinds => new()
    {
        { 400, ErrorKind.Validation },
        { 409, ErrorKind.Conflict },
        { 412, ErrorKind.PreconditionFailed },
        { 413, ErrorKind.TooLarge },
        { 422, ErrorKind.Unprocessable },
        { 423, ErrorKind.Locked },
        { 429, ErrorKind.Limit },
        { 418, ErrorKind.Unprocessable },
    };

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Each_status_of_a_refusal_is_the_kind_of_error_it_says(int status, ErrorKind kind)
    {
        using var response = Answer((HttpStatusCode)status, """{"code": "rag.dataset.busy", "title": "Busy.", "retryable": true}""");

        var reading = async () => await ContextTransport.EnsureAsync(response, Ct);

        var error = (await reading.Should().ThrowAsync<PlaneException>()).Which.Error;
        (error.Code, error.Kind, error.Message, error.Retryable).Should().Be(("rag.dataset.busy", kind, "Busy.", true));
        error.Details.Should().Contain("component", "prism-rag").And.Contain("componentCode", "rag.dataset.busy");
    }

    [Fact]
    public async Task A_refusals_fields_are_kept_each_with_what_was_said()
    {
        using var response = Answer(HttpStatusCode.BadRequest, """{"detail": "The dataset is not valid.", "errors": {"name": ["Too long.", "Taken."], "parser": "Unknown."}}""");

        var reading = async () => await ContextTransport.ReadAsync(response, Ct);

        var error = (await reading.Should().ThrowAsync<PlaneException>()).Which.Error;
        (error.Code, error.Message, error.Retryable).Should().Be(("studio.context.refused", "The dataset is not valid.", false));
        error.Fields.Select(f => (f.Field, f.Message)).Should().Equal(("name", "Too long."), ("name", "Taken."));
        error.Details.Should().NotContainKey("componentCode");
    }

    [Fact]
    public async Task A_body_that_is_not_a_problem_leaves_the_status_to_decide()
    {
        using var notJson = Answer(HttpStatusCode.NotFound, "<html>Not here</html>");
        var reading = async () => await ContextTransport.EnsureAsync(notJson, Ct);
        var error = (await reading.Should().ThrowAsync<PlaneException>()).Which.Error;
        (error.Code, error.Message).Should().Be((StudioErrors.NotFound, "Prism-RAG answered 404."));

        using var array = Answer(HttpStatusCode.Conflict, "[1, 2]");
        var conflict = async () => await ContextTransport.EnsureAsync(array, Ct);
        (await conflict.Should().ThrowAsync<PlaneException>()).Which.Error.Should().Match<Error>(e => e.Kind == ErrorKind.Conflict && e.Message == "Prism-RAG answered 409.");

        using var odd = Answer(HttpStatusCode.Forbidden, """{"code": 7, "detail": 8, "title": "Not yours."}""");
        var refused = async () => await ContextTransport.EnsureAsync(odd, Ct);
        (await refused.Should().ThrowAsync<PlaneException>()).Which.Error.Should().Match<Error>(e => e.Code == StudioErrors.AuthComponentRefused && e.Message.EndsWith("Not yours.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_success_without_a_body_or_unchanged_reads_as_nothing()
    {
        using var none = Answer(HttpStatusCode.NoContent);
        (await ContextTransport.ReadAsync(none, Ct)).ValueKind.Should().Be(JsonValueKind.Undefined);

        using var empty = Answer(HttpStatusCode.OK);
        (await ContextTransport.ReadAsync(empty, Ct)).ValueKind.Should().Be(JsonValueKind.Undefined);

        using var unchanged = Answer(HttpStatusCode.NotModified);
        (await ContextTransport.ReadAsync(unchanged, Ct)).ValueKind.Should().Be(JsonValueKind.Undefined);

        using var some = Answer(HttpStatusCode.OK, """{"id": "d1"}""");
        (await ContextTransport.ReadAsync(some, Ct)).GetProperty("id").GetString().Should().Be("d1");
    }
}
