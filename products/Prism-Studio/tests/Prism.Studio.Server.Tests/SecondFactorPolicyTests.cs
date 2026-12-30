using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Server.Tests;

/// <summary>A workspace can require a second factor (L08, section 4; the policy's <c>access.requireSecondFactor</c>): a member whose session was
/// opened without one is refused on the workspace's routes with <c>studio.workspace.second_factor_required</c>, while the routes of their account,
/// where one is set up, stay open; setting one up lets the session in, and removing the last one closes it again. The deployment's policy can ask
/// it of every workspace, which none lifts. A bearer credential is not a person's session and is not asked.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class SecondFactorPolicyTests(PostgreSqlFixture postgres)
{
    private const string Workspace = "/api/v1/workspaces/acme";

    [Fact]
    public async Task A_workspace_that_requires_a_second_factor_admits_a_member_only_once_they_have_set_one_up()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (mia, id) = await WorkspaceRoutesTests.SignUpAsync(rig, "Mia");
        await WorkspaceRoutesTests.MemberAsync(rig, id, "owner");
        (await mia.SendAsync(HttpMethod.Get, Workspace + "/policy")).Response.StatusCode.Should().Be(HttpStatusCode.OK, "the default policy asks nothing");

        var (saved, policy) = await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { access = new { requireSecondFactor = true } });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, policy.ToString());
        policy.GetProperty("policy").GetProperty("access").GetProperty("requireSecondFactor").GetBoolean().Should().BeTrue();
        policy.GetProperty("effective").GetProperty("requireSecondFactor").GetBoolean().Should().BeTrue();
        policy.GetProperty("deployment").GetProperty("requireSecondFactor").GetBoolean().Should().BeFalse("the deployment does not ask it: the workspace may lift its own rule");

        // The session was opened with a password alone: every route of the workspace refuses it, reads and changes alike.
        foreach (var (method, path) in new[] { (HttpMethod.Get, ""), (HttpMethod.Get, "/policy"), (HttpMethod.Get, "/members"), (HttpMethod.Put, "/policy") })
        {
            var (refused, problem) = await mia.SendAsync(method, Workspace + path, method == HttpMethod.Put ? new { } : null);
            refused.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{method} {path}");
            problem.GetProperty("code").GetString().Should().Be(StudioErrors.WorkspaceSecondFactorRequired);
            problem.GetProperty("code").GetString().Should().Be("studio.workspace.second_factor_required");
        }

        // The account's own routes are no workspace's: the person reads who they are and sets a second factor up.
        (await mia.SendAsync(HttpMethod.Get, "/api/v1/me")).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await mia.SendAsync(HttpMethod.Get, "/api/v1/me/mfa")).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        // A bearer credential is not a person's session.
        (await rig.SendAsync(HttpMethod.Get, "policy", ServerRig.Viewer)).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var (begun, enrolment) = await mia.SendAsync(HttpMethod.Post, "/api/v1/me/mfa/totp");
        begun.StatusCode.Should().Be(HttpStatusCode.OK, enrolment.ToString());
        var (confirmed, codes) = await mia.SendAsync(HttpMethod.Post, "/api/v1/me/mfa/totp:confirm", new { code = Code(enrolment.GetProperty("secret").GetString()!) });
        confirmed.StatusCode.Should().Be(HttpStatusCode.OK, codes.ToString());

        // The session the second factor was set up in has it: no new sign-in is needed.
        (await mia.SendAsync(HttpMethod.Get, Workspace + "/policy")).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        // Removing the last second factor takes it from the session too.
        (await mia.SendAsync(HttpMethod.Delete, "/api/v1/me/mfa/totp")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var (again, closed) = await mia.SendAsync(HttpMethod.Get, Workspace + "/policy");
        again.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        closed.GetProperty("code").GetString().Should().Be(StudioErrors.WorkspaceSecondFactorRequired);
        (await mia.SendAsync(HttpMethod.Get, "/api/v1/me")).Response.StatusCode.Should().Be(HttpStatusCode.OK, "the session itself stays");
    }

    [Fact]
    public async Task The_deployment_asks_it_of_every_workspace_and_a_workspace_does_not_lift_it()
    {
        await using var rig = await ServerRig.CreateAsync(postgres, policy: new DeploymentPolicy { Access = new AccessRules { RequireSecondFactor = true } });
        var (mia, id) = await WorkspaceRoutesTests.SignUpAsync(rig, "Mia");
        await WorkspaceRoutesTests.MemberAsync(rig, id, "owner");

        var (read, policy) = await rig.SendAsync(HttpMethod.Get, "policy", ServerRig.Admin);
        read.StatusCode.Should().Be(HttpStatusCode.OK, policy.ToString());
        policy.GetProperty("effective").GetProperty("requireSecondFactor").GetBoolean().Should().BeTrue();
        policy.GetProperty("deployment").GetProperty("requireSecondFactor").GetBoolean().Should().BeTrue("the editor shows the rule as the deployment's");

        // A workspace's policy that does not ask it is no excess (every policy stored before the rule is one), and changes nothing.
        var (saved, after) = await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { access = new { requireSecondFactor = false } });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, after.ToString());
        after.GetProperty("effective").GetProperty("requireSecondFactor").GetBoolean().Should().BeTrue();

        var (refused, problem) = await mia.SendAsync(HttpMethod.Get, Workspace + "/policy");
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        problem.GetProperty("code").GetString().Should().Be(StudioErrors.WorkspaceSecondFactorRequired);
    }

    // The code an authenticator app shows now for a secret in Base32 (RFC 6238: HMAC-SHA-1 over the 30-second step, six digits).
    private static string Code(string base32)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var secret = new List<byte>();
        var (buffer, bits) = (0, 0);
        foreach (var letter in base32.TrimEnd('=').ToUpperInvariant())
        {
            buffer = (buffer << 5) | alphabet.IndexOf(letter, StringComparison.Ordinal);
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                secret.Add((byte)(buffer >> bits));
                buffer &= (1 << bits) - 1;
            }
        }

        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, TimeProvider.System.GetUtcNow().ToUnixTimeSeconds() / 30);
#pragma warning disable CA5350 // RFC 6238 codes are HMAC-SHA-1, as the product computes them.
        var hash = HMACSHA1.HashData(secret.ToArray(), counter);
#pragma warning restore CA5350
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString(CultureInfo.InvariantCulture).PadLeft(6, '0');
    }
}
