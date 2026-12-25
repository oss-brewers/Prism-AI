using System.Net;
using Prism.Studio.Infrastructure.Limits;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T4.8: a caller past an app's limit is refused with <c>429</c> and <c>Retry-After</c>, and another caller is not.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RunLimitTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task One_caller_past_the_limit_is_told_when_to_come_back()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);

        for (var i = 0; i < RateLimit.AppCaller.Count; i++)
        {
            (await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", ServerRig.Builder, new { input = new { text = $"x{i}" } })).Response.IsSuccessStatusCode.Should().BeTrue();
        }

        var (refused, body) = await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", ServerRig.Builder, new { input = new { text = "one more" } });

        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        body.GetProperty("code").GetString().Should().Be(StudioErrors.RateLimited);
        body.GetProperty("retryable").GetBoolean().Should().BeTrue();
        int.Parse(refused.Headers.GetValues("Retry-After").Single(), System.Globalization.CultureInfo.InvariantCulture).Should().BeInRange(1, 60);
        (await rig.SendAsync(HttpMethod.Post, "apps/plain/runs", ServerRig.Admin, new { input = new { text = "another caller" } })).Response.IsSuccessStatusCode.Should().BeTrue();
    }
}
