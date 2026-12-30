using System.Data.Common;

namespace Prism.Studio.Publishing;

/// <summary>An app whose live version a publication moves to the version it makes, as the check before the publication found it.</summary>
/// <param name="Id">The app.</param>
/// <param name="Slug">Its slug.</param>
/// <param name="Gated">Whether evaluation sets gate its live version: such an app takes only a version that a run of each set has passed.</param>
public sealed record PublicationLiveApp(Guid Id, string Slug, bool Gated);

/// <summary>An app's live version as a publication set it.</summary>
/// <param name="Id">The app.</param>
/// <param name="Slug">Its slug.</param>
/// <param name="Version">The version that is live now.</param>
/// <param name="From">The version that was live before; null when the app was not live.</param>
public sealed record PublicationLiveChange(Guid Id, string Slug, int Version, int? From);

/// <summary>Who a publication's live versions are set for, when the one who applies them is not the one who asked: a publication that waited for a
/// second person is applied by its approver, and the history says who asked and who approved.</summary>
/// <param name="RequestedBy">Who asked, by subject.</param>
public sealed record PublicationLiveRequester(string RequestedBy);

/// <summary>The live versions of apps, as a publication sets them (L09, section 2.3): the Apps module checks each app as <c>PUT …/apps/{app}/live</c>
/// does (its permission, its design, its evaluation gates), and makes every change in the publication's own transaction with the history row, the
/// audit record and the event it writes for any change of a live version, so that the version and every app's switch are committed together or
/// not at all.</summary>
public interface IPublicationLive
{
    /// <summary>The apps a publication names, by identifier or slug, before anything is written: each is an app the caller sees and may set the
    /// live version of (<c>app.set_live</c>), and serves the design. For a change another person asked for and was allowed to ask
    /// (<paramref name="requester"/>), the apps are found without the caller's permission, as a pending change of a live version is applied.</summary>
    ValueTask<Result<IReadOnlyList<PublicationLiveApp>>> FindAsync(Guid design, IReadOnlyList<string> apps, PublicationLiveRequester? requester, CancellationToken ct);

    /// <summary>Whether each app's evaluation gates let a version that exists be made live: every set an app names has passed its latest run against
    /// it. Null when they do; the refusal of the first that does not (<c>studio.app.gate_failed</c>).</summary>
    ValueTask<Error?> GatesAsync(IReadOnlyList<PublicationLiveApp> apps, int version, CancellationToken ct);

    /// <summary>Makes the version live in each app, in the transaction given, which the caller commits: each app is locked and read again, and its
    /// change is recorded as any change of a live version is. An app that serves the version already is answered unchanged. A refusal leaves the
    /// transaction for the caller to roll back.</summary>
    ValueTask<Result<IReadOnlyList<PublicationLiveChange>>> ApplyAsync(DbTransaction transaction, Guid design, IReadOnlyList<PublicationLiveApp> apps, int version, string? reason,
        PublicationLiveRequester? requester, CancellationToken ct);
}
