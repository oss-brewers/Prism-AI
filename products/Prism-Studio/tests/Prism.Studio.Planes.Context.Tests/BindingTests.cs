using System.Diagnostics;
using System.Security.Cryptography;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>Bindings at the plane (T10.1): an address off the operator's list is refused at every call, even for a binding made while it was on it; a
/// credential is read by its name at each call, so that a rotated secret is used at once; and the request the plane builds carries only the listed
/// headers, the person's token in place of any credential, and <c>traceparent</c>.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed class BindingTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_address_outside_the_operators_list_is_refused_at_the_call()
    {
        await using var rig = await ContextRig.CreateAsync(postgres, o => o.AllowedEndpoints.Clear());
        var call = async () => await rig.Plane.GetCatalogueAsync(ContextRig.Ana, ContextRig.Remote, Ct);
        (await call.Should().ThrowAsync<PlaneException>()).Which.Error.Code.Should().Be(StudioErrors.AuthForbidden);
        rig.Rag.Hits.Should().Be(0, "nothing is sent to an address the operator does not allow");
        (await rig.Plane.CheckBindingAsync(ContextRig.Ana, ContextRig.Remote, Ct)).Supported.Should().BeFalse();
    }

    [Fact]
    public async Task A_credential_is_read_by_its_name_at_each_call()
    {
        await using var rig = await ContextRig.CreateAsync(postgres);
        await rig.Bindings.AddAsync(ContextRig.Acme, new ContextBinding("keyed", "Keyed", ContextBindingMode.Http) { Endpoint = rig.Rag.Address, CredentialSecret = "rag-key" }, "user:ada", Ct);
        var first = RandomNumberGenerator.GetBytes(32);
        rig.Secrets.Values["acme/rag-key"] = Convert.ToBase64String(first);
        rig.Rag.SharedKey = first;

        await rig.Plane.ForwardAsync(ContextRig.Ana, "keyed", new ForwardedRequest("GET", "/rag/v1/datasets/ds/documents"), Ct);
        rig.Rag.Seen.Should().ContainSingle(s => s.Algorithm == "HS256" && s.Subject == "user:ana" && s.Tenant == "acme");
        rig.Secrets.Reads.Should().Be(1);

        // The secret is rotated, and so is the key Prism-RAG trusts: the next call reads the new value.
        var second = RandomNumberGenerator.GetBytes(32);
        rig.Secrets.Values["acme/rag-key"] = Convert.ToBase64String(second);
        rig.Rag.SharedKey = second;
        var response = await rig.Plane.ForwardAsync(ContextRig.Ana, "keyed", new ForwardedRequest("GET", "/rag/v1/datasets/ds/documents"), Ct);
        response.Status.Should().Be(200);
        rig.Secrets.Reads.Should().Be(2);
        rig.Rag.Seen.Count(s => s.Algorithm == "HS256").Should().Be(2);

        // A value that is not a key of 256 bits is refused before any call.
        rig.Secrets.Values["acme/rag-key"] = Convert.ToBase64String(new byte[8]);
        var hits = rig.Rag.Hits;
        var short_ = async () => await rig.Plane.ForwardAsync(ContextRig.Ana, "keyed", new ForwardedRequest("GET", "/rag/v1/datasets/ds/documents"), Ct);
        (await short_.Should().ThrowAsync<PlaneException>()).Which.Error.Code.Should().Be(StudioErrors.ContextUnavailable);
        rig.Rag.Hits.Should().Be(hits);
    }

    [Theory]
    [InlineData(ContextRig.Remote)]
    [InlineData(ContextRig.Local)]
    public async Task A_forwarded_request_carries_only_the_listed_headers_and_the_persons_token(string binding)
    {
        await using var rig = await ContextRig.CreateAsync(postgres);
        using var activity = new Activity("test").SetIdFormat(ActivityIdFormat.W3C).Start();
        await rig.Plane.ForwardAsync(ContextRig.Ana, binding, new ForwardedRequest("GET", "/rag/v1/datasets/ds/documents")
        {
            Headers = [new("Accept", "application/json"), new("If-None-Match", "\"docs-0\""), new("Authorization", "Bearer psk_stolen"), new("Cookie", "prism_session=1"), new("X-Forwarded-For", "10.0.0.1")],
        }, Ct);

        var sent = rig.Rag.Requests.Single(r => r.Path == "/rag/v1/datasets/ds/documents");
        sent.Headers.Should().ContainKey("Accept").And.ContainKey("If-None-Match").And.ContainKey("traceparent");
        sent.Headers["traceparent"].Should().Contain(activity.TraceId.ToString());
        sent.Headers.Should().NotContainKey("Cookie").And.NotContainKey("X-Forwarded-For");
        sent.Headers["Authorization"].Should().NotContain("psk_stolen", "the person's credential is replaced by a token for prism-rag");
        rig.Rag.Seen.Should().ContainSingle(s => s.Subject == "user:ana");
    }
}
