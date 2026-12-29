using Prism.Studio.Artefacts;

namespace Prism.Studio.Publishing;

/// <summary>A draft published as a test (L04, section 9): the design and the entry artefact a run of the draft starts, which expires in an hour.</summary>
/// <param name="Design">The design.</param>
/// <param name="Entry">The test publication's entry.</param>
public sealed record DraftTestEntry(Guid Design, ArtefactRef Entry);

/// <summary>Publishes a design's draft as a test for another module, such as an evaluation of the draft (T11.5), as the caller: the caller must
/// hold the permission to run tests of the design, and the draft must still be the one the hash names.</summary>
public interface IDraftTests
{
    /// <summary>Publishes the draft as a test, or refuses with Studio's error.</summary>
    ValueTask<Result<DraftTestEntry>> PublishTestAsync(string solution, string design, string draftHash, CancellationToken ct);
}
