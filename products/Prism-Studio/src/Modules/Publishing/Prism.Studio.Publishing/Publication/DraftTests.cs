namespace Prism.Studio.Publishing.Publication;

/// <summary>The test publication of a draft (<see cref="Publisher.TestAsync"/>) for another module (T11.5).</summary>
/// <param name="publisher">The publisher.</param>
public sealed class DraftTests(Publisher publisher) : IDraftTests
{
    /// <inheritdoc />
    public async ValueTask<Result<DraftTestEntry>> PublishTestAsync(string solution, string design, string draftHash, CancellationToken ct)
    {
        var test = await publisher.TestAsync(solution, design, draftHash, ct);
        return test.IsSuccess ? new DraftTestEntry(test.Value!.Design.Id, test.Value.Entry) : test.Error!;
    }
}
