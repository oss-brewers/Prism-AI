using PrismRag.Abstractions.Operations;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Storage;
using PrismRag.Platform.Application;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Platform.Tests;

/// <summary>
/// The retention job through the whole API host (FR-ADM-012; design document 02, section 11), its clock a fake one:
/// temporary blobs go after their period and newer ones stay, and a tenant's own period, which an operator sets, wins.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class RetentionJobsTests(PostgresFixture server) : IAsyncLifetime
{
    private DataLifecycleApi _api = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _api = await DataLifecycleApi.StartAsync(server, workers: false);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Temporary_blobs__go_after_their_period__and_a_tenants_own_period_wins()
    {
        var administrator = await _api.AdministratorAsync();
        var owner = await _api.SignUpAsync("Owner");
        var other = await _api.SignUpAsync("Other");
        var blobs = _api.Services.GetRequiredService<IBlobStore>();
        var ownerPart = BlobKey.Temporary(owner.Personal, "upload-part-00001");
        var otherPart = BlobKey.Temporary(other.Personal, "upload-part-00001");
        await blobs.PutAsync(ownerPart, new MemoryStream([1, 2, 3]), null, Cancellation);
        await blobs.PutAsync(otherPart, new MemoryStream([1, 2, 3]), null, Cancellation);
        // The tenants have data to purge: their counters say so to the tenant directory.
        await _api.ExecuteAsync("INSERT INTO quota_usage (workspace_id, kind, period_start, used, updated_at) VALUES (@p0, 'Storage', DATE '0001-01-01', 3, now()), (@p1, 'Storage', DATE '0001-01-01', 3, now())", owner.Personal.Value, other.Personal.Value);
        (await administrator.Browser.SendAsync(HttpMethod.Put, $"/api/v1/admin/tenants/{other.Personal}/retention/temporaryBlobs", new SetRetentionRequest(48))).StatusCode.Should().Be(HttpStatusCode.OK);

        var pass = await JobAt(TimeProvider.System.GetUtcNow().AddHours(25)).RunAsync(Cancellation);

        (await blobs.HeadAsync(ownerPart, Cancellation)).Should().BeNull("a temporary blob is kept for 24 hours");
        (await blobs.HeadAsync(otherPart, Cancellation)).Should().NotBeNull("that tenant keeps its temporary blobs for 48 hours");
        pass.Single(line => line.Purger == "platform.temporary_blobs").Removed.Should().BeGreaterThanOrEqualTo(1);
    }

    private RetentionJobs JobAt(DateTimeOffset now) => new(
        _api.Services.GetServices<IRetentionPurger>(),
        _api.Services.GetRequiredService<ISettings>(),
        new RetentionOptions(),
        new FakeTimeProvider(now),
        NullLogger<RetentionJobs>.Instance);
}
