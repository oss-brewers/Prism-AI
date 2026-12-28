using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Planes;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>A browser of the test server: it keeps the cookies the server sets and sends the forgery token on a change.</summary>
internal sealed class Browser(HttpClient client)
{
    private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);

    public bool SendForgeryToken { get; set; } = true;

    /// <summary>The cookie header the browser sends, for a request it does not send itself, such as a stream read as it arrives.</summary>
    public IEnumerable<string> Cookies => _cookies.Count > 0 ? [string.Join("; ", _cookies.Select(cookie => $"{cookie.Key}={cookie.Value}"))] : [];

    public Task<(HttpResponseMessage Response, JsonElement Body)> SendAsync(HttpMethod method, string path, object? body = null, IReadOnlyDictionary<string, string>? headers = null) =>
        SendContentAsync(method, path, body is null ? null : JsonContent.Create(body), headers);

    /// <summary>A request with a body of any form, such as a multipart form.</summary>
    public async Task<(HttpResponseMessage Response, JsonElement Body)> SendContentAsync(HttpMethod method, string path, HttpContent? content, IReadOnlyDictionary<string, string>? headers = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            request.Headers.Add(name, value);
        }

        if (_cookies.Count > 0)
        {
            request.Headers.Add("Cookie", string.Join("; ", _cookies.Select(cookie => $"{cookie.Key}={cookie.Value}")));
        }

        if (SendForgeryToken && method != HttpMethod.Get && _cookies.TryGetValue("prism-studio-csrf", out var forgery))
        {
            request.Headers.Add("X-CSRF-Token", Uri.UnescapeDataString(forgery));
        }

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        foreach (var header in response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [])
        {
            var pair = header.Split(';')[0];
            var separator = pair.IndexOf('=', StringComparison.Ordinal);
            var (name, value) = (pair[..separator], pair[(separator + 1)..]);
            if (value.Length == 0 || header.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
            {
                _cookies.Remove(name);
            }
            else
            {
                _cookies[name] = value;
            }
        }

        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response, text.Length > 0 && text[0] is '{' or '[' ? JsonElement.Parse(text) : default);
    }
}

/// <summary>Records the invitations' emails, with their tokens.</summary>
internal sealed class RecordingInvitationMail : IInvitationMail
{
    public List<(string Email, string Workspace, string Role, string Token)> Sent { get; } = [];

    public Task SendAsync(string email, string workspaceName, string role, string token, int days, CancellationToken cancellationToken)
    {
        lock (Sent)
        {
            Sent.Add((email, workspaceName, role, token));
        }

        return Task.CompletedTask;
    }
}

/// <summary>T4.2: a person signed in reaches the workspaces they are a member of, directly or through a directory group, in a state that admits
/// the request; creates a workspace as its owner; and the members, the invitations and the operator's routes keep their rules (L08, sections 2
/// and 3.2; L09, section 3.1).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class WorkspaceRoutesTests(PostgreSqlFixture postgres)
{
    private const string Password = "a long enough passphrase";
    private const string Acme = "/api/v1/workspaces/acme";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_member_reaches_the_workspace_and_a_stranger_learns_nothing_of_it()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ana, anaId) = await SignUpAsync(rig, "Ana");
        var (stranger, _) = await SignUpAsync(rig, "Sam");
        await MemberAsync(rig, anaId, "builder");

        var (listed, list) = await ana.SendAsync(HttpMethod.Get, "/api/v1/workspaces");
        listed.StatusCode.Should().Be(HttpStatusCode.OK);
        list.GetProperty("items").EnumerateArray().Should().ContainSingle(w => w.GetProperty("id").GetString() == "acme" && w.GetProperty("role").GetString() == "builder");
        var (_, me) = await ana.SendAsync(HttpMethod.Get, "/api/v1/me");
        me.GetProperty("workspaces").EnumerateArray().Should().ContainSingle(w => w.GetProperty("slug").GetString() == "acme");

        var (read, workspace) = await ana.SendAsync(HttpMethod.Get, Acme);
        read.StatusCode.Should().Be(HttpStatusCode.OK);
        workspace.GetProperty("role").GetString().Should().Be("builder");
        workspace.GetProperty("state").GetString().Should().Be("active");
        (await ana.SendAsync(HttpMethod.Get, Acme + "/members")).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        (await stranger.SendAsync(HttpMethod.Get, Acme + "/members")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await stranger.SendAsync(HttpMethod.Get, "/api/v1/workspaces")).Body.GetProperty("items").GetArrayLength().Should().Be(0);
        (await new Browser(rig.App.GetTestClient()).SendAsync(HttpMethod.Get, Acme)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_person_creates_a_workspace_as_its_owner_and_a_taken_address_is_refused()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ana, _) = await SignUpAsync(rig, "Ana");

        var (created, operation) = await ana.SendAsync(HttpMethod.Post, "/api/v1/workspaces", new { slug = "globex", name = "Globex" });
        created.StatusCode.Should().Be(HttpStatusCode.Accepted, operation.ToString());
        operation.GetProperty("kind").GetString().Should().Be("create");
        var (_, list) = await ana.SendAsync(HttpMethod.Get, "/api/v1/workspaces");
        list.GetProperty("items").EnumerateArray().Should().ContainSingle(w => w.GetProperty("id").GetString() == "globex"
            && w.GetProperty("role").GetString() == "owner" && w.GetProperty("state").GetString() == "provisioning");

        // A workspace being provisioned answers for itself and its provisioning, and nothing else yet.
        (await ana.SendAsync(HttpMethod.Get, "/api/v1/workspaces/globex")).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ana.SendAsync(HttpMethod.Get, "/api/v1/workspaces/globex/provisioning")).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await ana.SendAsync(HttpMethod.Post, "/api/v1/workspaces/globex/provisioning:retry")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var (closed, problem) = await ana.SendAsync(HttpMethod.Get, "/api/v1/workspaces/globex/members");
        closed.StatusCode.Should().Be(HttpStatusCode.Conflict);
        problem.GetProperty("code").GetString().Should().Be("studio.workspace.not_active");

        var (taken, refusal) = await ana.SendAsync(HttpMethod.Post, "/api/v1/workspaces", new { slug = "acme", name = "Mine" });
        taken.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        refusal.GetProperty("code").GetString().Should().Be("studio.validation");
        refusal.GetProperty("errors").EnumerateArray().Should().ContainSingle(e => e.GetProperty("field").GetString() == "slug" && e.GetProperty("code").GetString() == "taken");
        (await ana.SendAsync(HttpMethod.Post, "/api/v1/workspaces", new { slug = "No Spaces", name = "x" })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Roles_change_by_their_rules_and_the_last_owner_stays()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (owner, ownerId) = await SignUpAsync(rig, "Olu");
        var (admin, adminId) = await SignUpAsync(rig, "Ada");
        var (viewer, viewerId) = await SignUpAsync(rig, "Vic");
        await MemberAsync(rig, ownerId, "owner");
        await MemberAsync(rig, adminId, "admin");
        await MemberAsync(rig, viewerId, "viewer");

        var (changed, member) = await admin.SendAsync(HttpMethod.Patch, $"{Acme}/members/{viewerId}", new { role = "builder" });
        changed.StatusCode.Should().Be(HttpStatusCode.OK, member.ToString());
        member.GetProperty("role").GetString().Should().Be("builder");
        member.GetProperty("person").GetProperty("name").GetString().Should().Be("Vic");
        (await admin.SendAsync(HttpMethod.Patch, $"{Acme}/members/{viewerId}", new { role = "owner" })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.SendAsync(HttpMethod.Delete, $"{Acme}/members/{ownerId}")).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await viewer.SendAsync(HttpMethod.Patch, $"{Acme}/members/{adminId}", new { role = "viewer" })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (kept, problem) = await owner.SendAsync(HttpMethod.Patch, $"{Acme}/members/{ownerId}", new { role = "admin" });
        kept.StatusCode.Should().Be(HttpStatusCode.Conflict);
        problem.GetProperty("code").GetString().Should().Be("studio.workspace.last_owner");
        (await owner.SendAsync(HttpMethod.Delete, $"{Acme}/members/{ownerId}")).Response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // The owner makes another owner, and may then step down; a member may leave.
        (await owner.SendAsync(HttpMethod.Patch, $"{Acme}/members/{adminId}", new { role = "owner" })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await owner.SendAsync(HttpMethod.Patch, $"{Acme}/members/{ownerId}", new { role = "admin" })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await viewer.SendAsync(HttpMethod.Delete, $"{Acme}/members/{viewerId}")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await viewer.SendAsync(HttpMethod.Get, Acme)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var records = (await rig.Agents.QueryAuditAsync(Reader(), new AuditQuery { Limit = 500 }, Ct)).Records.Select(r => r.Entry).ToList();
        records.Should().Contain(r => r.Action == "studio.member.role_changed" && r.TargetId == viewerId.ToString() && r.Details["from"] == "viewer" && r.Details["to"] == "builder");
        records.Should().Contain(r => r.Action == "studio.member.removed" && r.TargetId == viewerId.ToString() && r.ActorId == $"user:{viewerId:D}");
    }

    [Fact]
    public async Task An_invitation_is_accepted_once_by_its_address_and_a_revoked_one_not_at_all()
    {
        var mail = new RecordingInvitationMail();
        await using var rig = await ServerRig.CreateAsync(postgres, configure: services => services.Replace(ServiceDescriptor.Singleton<IInvitationMail>(mail)));
        var (admin, adminId) = await SignUpAsync(rig, "Ada");
        await MemberAsync(rig, adminId, "admin");
        var email = $"guest-{Guid.NewGuid():N}@example.com";

        (await admin.SendAsync(HttpMethod.Post, $"{Acme}/invitations", new { emails = new[] { email }, role = "owner" })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var (sent, page) = await admin.SendAsync(HttpMethod.Post, $"{Acme}/invitations", new { emails = new[] { email, "other@example.com" }, role = "builder" });
        sent.StatusCode.Should().Be(HttpStatusCode.Created, page.ToString());
        page.GetProperty("items").GetArrayLength().Should().Be(2);
        page.GetProperty("items")[0].GetProperty("invitedBy").GetProperty("name").GetString().Should().Be("Ada");
        mail.Sent.Should().HaveCount(2).And.OnlyContain(m => m.Workspace == "acme" && m.Role == "builder");
        var token = mail.Sent.Single(m => m.Email == email).Token;
        (await rig.App.Services.GetRequiredService<IRegistrationInvitations>().IsInvitedAsync(email, token, Ct)).Should().BeTrue();
        (await rig.App.Services.GetRequiredService<IRegistrationInvitations>().IsInvitedAsync("someone@example.com", token, Ct)).Should().BeFalse();

        var (someone, _) = await SignUpAsync(rig, "Someone");
        (await someone.SendAsync(HttpMethod.Post, "/api/v1/invitations:accept", new { token })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (guest, guestId) = await SignUpAsync(rig, "Gus", email);
        var (accepted, workspace) = await guest.SendAsync(HttpMethod.Post, "/api/v1/invitations:accept", new { token });
        accepted.StatusCode.Should().Be(HttpStatusCode.OK, workspace.ToString());
        workspace.GetProperty("role").GetString().Should().Be("builder");
        var (_, again) = await guest.SendAsync(HttpMethod.Post, "/api/v1/invitations:accept", new { token });
        again.GetProperty("code").GetString().Should().Be("studio.invitation.invalid");
        var (_, members) = await admin.SendAsync(HttpMethod.Get, $"{Acme}/members");
        members.GetProperty("items").EnumerateArray().Should().Contain(m => m.GetProperty("id").GetString() == guestId.ToString() && m.GetProperty("role").GetString() == "builder");

        // The other invitation is pending until revoked; a member's address is not invited again.
        var (_, pending) = await admin.SendAsync(HttpMethod.Get, $"{Acme}/invitations");
        var other = pending.GetProperty("items").EnumerateArray().Single();
        other.GetProperty("email").GetString().Should().Be("other@example.com");
        (await admin.SendAsync(HttpMethod.Delete, $"{Acme}/invitations/{other.GetProperty("id").GetString()}")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await admin.SendAsync(HttpMethod.Get, $"{Acme}/invitations")).Body.GetProperty("items").GetArrayLength().Should().Be(0);
        (await rig.App.Services.GetRequiredService<IRegistrationInvitations>().IsInvitedAsync("other@example.com", mail.Sent.Single(m => m.Email == "other@example.com").Token, Ct)).Should().BeFalse();
        (await admin.SendAsync(HttpMethod.Post, $"{Acme}/invitations", new { emails = new[] { email }, role = "viewer" })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var records = (await rig.Agents.QueryAuditAsync(Reader(), new AuditQuery { Limit = 500 }, Ct)).Records.Select(r => r.Entry).ToList();
        records.Count(r => r.Action == "studio.invitation.sent").Should().Be(2);
        records.Should().Contain(r => r.Action == "studio.invitation.revoked");
        records.Should().Contain(r => r.Action == "studio.member.added" && r.TargetId == guestId.ToString() && r.Details["to"] == "builder");
    }

    [Fact]
    public async Task A_directory_group_gives_its_members_its_role_and_the_strongest_role_wins()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (gina, ginaId) = await SignUpAsync(rig, "Gina");
        var (vic, vicId) = await SignUpAsync(rig, "Vic");
        await MemberAsync(rig, vicId, "viewer");
        await ExecuteAsync(rig, """
            INSERT INTO prism_studio.groups (id, display_name, created_at, updated_at) VALUES ('7b0c4a39-0000-7000-8000-000000000001', 'Finance', now(), now());
            INSERT INTO prism_studio.group_members (group_id, user_id) VALUES ('7b0c4a39-0000-7000-8000-000000000001', @a), ('7b0c4a39-0000-7000-8000-000000000001', @b);
            INSERT INTO prism_studio.group_workspace_roles (group_id, workspace_id, role) VALUES ('7b0c4a39-0000-7000-8000-000000000001', 'acme', 'builder');
            """, ("a", ginaId), ("b", vicId));

        var (_, workspace) = await gina.SendAsync(HttpMethod.Get, Acme);
        workspace.GetProperty("role").GetString().Should().Be("builder", "Gina is a member through the group only");
        (await vic.SendAsync(HttpMethod.Get, Acme)).Body.GetProperty("role").GetString().Should().Be("builder", "the group's role is stronger than Vic's own");

        var (_, members) = await gina.SendAsync(HttpMethod.Get, $"{Acme}/members");
        var listed = members.GetProperty("items").EnumerateArray().ToList();
        listed.Should().Contain(m => m.GetProperty("id").GetString() == ginaId.ToString() && m.GetProperty("role").GetString() == "builder"
            && m.GetProperty("groups").EnumerateArray().Single().GetString() == "Finance");
        listed.Should().Contain(m => m.GetProperty("id").GetString() == vicId.ToString() && m.GetProperty("role").GetString() == "viewer");
    }

    [Fact]
    public async Task A_suspended_workspace_is_read_only_for_its_administrators_and_closed_to_others()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (admin, adminId) = await SignUpAsync(rig, "Ada");
        var (viewer, viewerId) = await SignUpAsync(rig, "Vic");
        await MemberAsync(rig, adminId, "admin");
        await MemberAsync(rig, viewerId, "viewer");
        await rig.WorkspaceAsync("suspended");

        (await admin.SendAsync(HttpMethod.Get, $"{Acme}/members")).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var (changed, problem) = await admin.SendAsync(HttpMethod.Patch, Acme, new { name = "Renamed" });
        changed.StatusCode.Should().Be(HttpStatusCode.Conflict);
        problem.GetProperty("code").GetString().Should().Be("studio.workspace.not_active");
        (await viewer.SendAsync(HttpMethod.Get, Acme)).Response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_change_by_session_needs_the_forgery_token()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (admin, adminId) = await SignUpAsync(rig, "Ada");
        await MemberAsync(rig, adminId, "admin");

        admin.SendForgeryToken = false;
        var (refused, problem) = await admin.SendAsync(HttpMethod.Patch, Acme, new { name = "Renamed" });
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        problem.GetProperty("code").GetString().Should().Be("studio.auth.forgery_failed");
        admin.SendForgeryToken = true;
        var (renamed, workspace) = await admin.SendAsync(HttpMethod.Patch, Acme, new { name = "Acme Ltd" });
        renamed.StatusCode.Should().Be(HttpStatusCode.OK, workspace.ToString());
        workspace.GetProperty("name").GetString().Should().Be("Acme Ltd");
    }

    [Fact]
    public async Task The_operator_reads_every_workspace_and_suspends_and_resumes_one()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (owner, ownerId) = await SignUpAsync(rig, "Olu");
        await MemberAsync(rig, ownerId, "owner");
        (await owner.SendAsync(HttpMethod.Get, "/api/v1/admin/workspaces")).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (op, opId) = await SignUpAsync(rig, "Operator");
        await ExecuteAsync(rig, "UPDATE prism_studio.users SET is_operator = true WHERE id = @u", ("u", opId));
        (op, _) = await SignInAsync(rig, (await EmailOfAsync(rig, opId))!);

        var (listed, page) = await op.SendAsync(HttpMethod.Get, "/api/v1/admin/workspaces");
        listed.StatusCode.Should().Be(HttpStatusCode.OK, page.ToString());
        var acme = page.GetProperty("items").EnumerateArray().Single(w => w.GetProperty("slug").GetString() == "acme");
        acme.GetProperty("members").GetInt32().Should().Be(1);
        acme.GetProperty("owners").EnumerateArray().Single().GetString().Should().EndWith("@example.com");
        (await op.SendAsync(HttpMethod.Get, Acme)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, "the operator is no member of acme");

        var (suspended, view) = await op.SendAsync(HttpMethod.Post, "/api/v1/admin/workspaces/acme:suspend", new { reason = "unpaid" });
        suspended.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        view.GetProperty("state").GetString().Should().Be("suspended");
        (await op.SendAsync(HttpMethod.Post, "/api/v1/admin/workspaces/acme:suspend", new { })).Response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await op.SendAsync(HttpMethod.Post, "/api/v1/admin/workspaces/acme:resume")).Body.GetProperty("state").GetString().Should().Be("active");
        (await op.SendAsync(HttpMethod.Post, "/api/v1/admin/workspaces/nowhere:resume")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await op.SendAsync(HttpMethod.Get, "/api/v1/admin/policy")).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var records = (await rig.Agents.QueryAuditAsync(Reader(), new AuditQuery { Limit = 500 }, Ct)).Records.Select(r => r.Entry).ToList();
        records.Should().Contain(r => r.Action == "studio.workspace.suspended" && r.Outcome == "requested" && r.ActorId == $"user:{opId:D}");
    }

    internal static async Task<(Browser Browser, Guid Id)> SignUpAsync(ServerRig rig, string name, string? email = null)
    {
        email ??= $"{name.ToLowerInvariant()}-{Guid.NewGuid():N}@example.com";
        var browser = new Browser(rig.App.GetTestClient());
        await browser.SendAsync(HttpMethod.Get, "/api/v1/auth/options");
        var (registered, problem) = await browser.SendAsync(HttpMethod.Post, "/api/v1/auth/register", new { email, password = Password, displayName = name });
        ((int)registered.StatusCode).Should().BeLessThan(300, problem.ToString());
        return await SignInAsync(rig, email);
    }

    internal static async Task<(Browser Browser, Guid Id)> SignInAsync(ServerRig rig, string email)
    {
        var browser = new Browser(rig.App.GetTestClient());
        await browser.SendAsync(HttpMethod.Get, "/api/v1/auth/options");
        var (signedIn, me) = await browser.SendAsync(HttpMethod.Post, "/api/v1/auth/sign-in", new { email, password = Password });
        signedIn.StatusCode.Should().Be(HttpStatusCode.OK, me.ToString());
        return (browser, Guid.Parse(me.GetProperty("id").GetString()!));
    }

    internal static Task MemberAsync(ServerRig rig, Guid user, string role) =>
        ExecuteAsync(rig, "INSERT INTO prism_studio.workspace_members (workspace_id, user_id, role, joined_at) VALUES ('acme', @u, @r, now())", ("u", user), ("r", role));

    private static async Task<string?> EmailOfAsync(ServerRig rig, Guid user)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT email::text FROM prism_studio.users WHERE id = @u", connection);
        command.Parameters.AddWithValue("u", user);
        return (string?)await command.ExecuteScalarAsync(Ct);
    }

    internal static async Task ExecuteAsync(ServerRig rig, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("SELECT set_config('prism.system_scope', 'on', true)", connection, tx))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }

        await using (var command = new NpgsqlCommand(sql, connection, tx))
        {
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            await command.ExecuteNonQueryAsync(Ct);
        }

        await tx.CommitAsync(Ct);
    }

    private static Principal Reader() => new Principal(ServerRig.Acme, "user:ada", PrincipalKind.User).WithPermissions(["audit.read"]);
}
