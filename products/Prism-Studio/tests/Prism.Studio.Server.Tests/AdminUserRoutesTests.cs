using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Studio.Planes;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>The operator's administration of accounts (design 12, section 6.13; L08, section 2): every account with its state, second factors and
/// workspaces; disabling, enabling, ending sessions, resetting second factors, deleting, and making an operator. Only an operator reaches the
/// routes; the deployment keeps an active operator; an operator does not lock themselves out; each change is recorded in the system chain.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class AdminUserRoutesTests(PostgreSqlFixture postgres)
{
    private const string Users = "/api/v1/admin/users";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_operator_lists_searches_and_reads_accounts_with_their_workspaces_and_nobody_else_does()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ana, anaId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Ana");
        var (_, benId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Ben");
        await WorkspaceRoutesTests.MemberAsync(rig, anaId, "builder");

        // Ben is a viewer of acme directly and an administrator through a directory group: the stronger role shows.
        await WorkspaceRoutesTests.MemberAsync(rig, benId, "viewer");
        var group = Guid.CreateVersion7();
        await WorkspaceRoutesTests.ExecuteAsync(rig, "INSERT INTO prism_studio.groups (id, display_name, external_id, created_at, updated_at) VALUES (@g, 'Platform', 'platform', now(), now())", ("g", group));
        await WorkspaceRoutesTests.ExecuteAsync(rig, "INSERT INTO prism_studio.group_members (group_id, user_id) VALUES (@g, @u)", ("g", group), ("u", benId));
        await WorkspaceRoutesTests.ExecuteAsync(rig, "INSERT INTO prism_studio.group_workspace_roles (group_id, workspace_id, role) VALUES (@g, 'acme', 'admin')", ("g", group));

        // A member, however strong their role, and a key are no operator.
        var (forbidden, problem) = await ana.SendAsync(HttpMethod.Get, Users);
        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        problem.GetProperty("code").GetString().Should().Be("studio.auth.forbidden");
        (await ana.SendAsync(HttpMethod.Get, $"{Users}/{benId}")).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ana.SendAsync(HttpMethod.Post, $"{Users}/{benId}:disable")).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ana.SendAsync(HttpMethod.Delete, $"{Users}/{benId}")).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Get, Users, ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a workspace's administrator is no operator");
        (await new Browser(rig.Client).SendAsync(HttpMethod.Get, Users)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var (op, opId) = await OperatorAsync(rig);
        var (listed, page) = await op.SendAsync(HttpMethod.Get, Users);
        listed.StatusCode.Should().Be(HttpStatusCode.OK, page.ToString());
        page.GetProperty("total").GetInt64().Should().Be(3);
        NextCursor(page).Should().BeNull("the last page has no cursor");
        var items = page.GetProperty("items").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("name").GetString()).Should().Equal("Ana", "Ben", "Operator");

        var first = items[0];
        first.GetProperty("id").GetGuid().Should().Be(anaId);
        first.GetProperty("email").GetString().Should().EndWith("@example.com");
        first.GetProperty("state").GetString().Should().Be("active");
        first.GetProperty("isOperator").GetBoolean().Should().BeFalse();
        first.GetProperty("mfa").GetProperty("enrolled").GetBoolean().Should().BeFalse();
        first.GetProperty("lastSignInAt").GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5));
        first.GetProperty("sessions").GetInt32().Should().Be(1);
        first.GetProperty("provisioned").GetBoolean().Should().BeFalse();
        var workspace = first.GetProperty("workspaces").EnumerateArray().Single();
        (workspace.GetProperty("slug").GetString(), workspace.GetProperty("name").GetString(), workspace.GetProperty("role").GetString()).Should().Be(("acme", "acme", "builder"));
        items[1].GetProperty("workspaces").EnumerateArray().Single().GetProperty("role").GetString().Should().Be("admin", "the strongest of a direct role and a group's");
        var operatorItem = items[2];
        operatorItem.GetProperty("id").GetGuid().Should().Be(opId);
        operatorItem.GetProperty("isOperator").GetBoolean().Should().BeTrue();
        operatorItem.GetProperty("workspaces").GetArrayLength().Should().Be(0, "an operator need belong to no workspace");

        // By name or by address, whatever the case; a wildcard is taken literally.
        (await ItemsAsync(op, $"{Users}?search=ANA")).Select(i => i.GetProperty("id").GetGuid()).Should().Equal(anaId);
        var address = first.GetProperty("email").GetString()!;
        (await ItemsAsync(op, $"{Users}?search={Uri.EscapeDataString(address[..(address.IndexOf('@', StringComparison.Ordinal) + 3)])}")).Should().ContainSingle();
        (await ItemsAsync(op, $"{Users}?search=%25")).Should().BeEmpty();

        // Paged: each page's cursor leads to the next, and the last has none.
        var seen = new List<string>();
        string? cursor = null;
        do
        {
            var (_, part) = await op.SendAsync(HttpMethod.Get, $"{Users}?limit=2{(cursor is null ? string.Empty : "&cursor=" + cursor)}");
            seen.AddRange(part.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()!));
            part.GetProperty("total").GetInt64().Should().Be(3);
            cursor = NextCursor(part);
        }
        while (cursor is not null);
        seen.Should().Equal("Ana", "Ben", "Operator");

        var (badState, stateProblem) = await op.SendAsync(HttpMethod.Get, $"{Users}?state=asleep");
        badState.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        stateProblem.GetProperty("code").GetString().Should().Be("studio.validation");
        stateProblem.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("state");
        (await op.SendAsync(HttpMethod.Get, $"{Users}?cursor=nonsense")).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (read, one) = await op.SendAsync(HttpMethod.Get, $"{Users}/{benId}");
        read.StatusCode.Should().Be(HttpStatusCode.OK, one.ToString());
        one.GetProperty("name").GetString().Should().Be("Ben");
        var (missing, notFound) = await op.SendAsync(HttpMethod.Get, $"{Users}/{Guid.NewGuid()}");
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        notFound.GetProperty("code").GetString().Should().Be("studio.user.not_found");
        (await op.SendAsync(HttpMethod.Get, $"{Users}/nobody")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_operator_disables_and_enables_an_account_and_ends_its_sessions()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ana, anaId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Ana");
        var anaEmail = (await EmailOfAsync(rig, anaId))!;
        var (op, opId) = await OperatorAsync(rig);

        // A change by a session needs the forgery token, as every other.
        op.SendForgeryToken = false;
        var (unforged, forgery) = await op.SendAsync(HttpMethod.Post, $"{Users}/{anaId}:disable");
        unforged.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        forgery.GetProperty("code").GetString().Should().Be("studio.auth.forgery_failed");
        op.SendForgeryToken = true;

        var (disabled, view) = await op.SendAsync(HttpMethod.Post, $"{Users}/{anaId}:disable");
        disabled.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        view.GetProperty("state").GetString().Should().Be("disabled");
        view.GetProperty("sessions").GetInt32().Should().Be(0);
        (await ana.SendAsync(HttpMethod.Get, "/api/v1/me")).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a disabled account's sessions end at once");
        (await TrySignInAsync(rig, anaEmail)).Should().Be(HttpStatusCode.Unauthorized, "and it cannot sign in");
        (await ItemsAsync(op, $"{Users}?state=disabled")).Select(i => i.GetProperty("id").GetGuid()).Should().Equal(anaId);
        (await ItemsAsync(op, $"{Users}?state=active")).Select(i => i.GetProperty("id").GetGuid()).Should().Equal(opId);
        (await op.SendAsync(HttpMethod.Post, $"{Users}/{anaId}:disable")).Body.GetProperty("state").GetString().Should().Be("disabled", "disabling twice changes nothing");

        var (enabled, again) = await op.SendAsync(HttpMethod.Post, $"{Users}/{anaId}:enable");
        enabled.StatusCode.Should().Be(HttpStatusCode.OK, again.ToString());
        again.GetProperty("state").GetString().Should().Be("active");
        (ana, _) = await WorkspaceRoutesTests.SignInAsync(rig, anaEmail);
        (await ana.SendAsync(HttpMethod.Get, "/api/v1/me")).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var (ended, after) = await op.SendAsync(HttpMethod.Post, $"{Users}/{anaId}:end-sessions");
        ended.StatusCode.Should().Be(HttpStatusCode.OK, after.ToString());
        after.GetProperty("state").GetString().Should().Be("active");
        after.GetProperty("sessions").GetInt32().Should().Be(0);
        (await ana.SendAsync(HttpMethod.Get, "/api/v1/me")).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await TrySignInAsync(rig, anaEmail)).Should().Be(HttpStatusCode.OK, "ending sessions does not stop the account");

        (await op.SendAsync(HttpMethod.Post, $"{Users}/{Guid.NewGuid()}:disable")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await op.SendAsync(HttpMethod.Post, $"{Users}/{Guid.NewGuid()}:enable")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await op.SendAsync(HttpMethod.Post, $"{Users}/{Guid.NewGuid()}:end-sessions")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Each change is in the system chain, by the operator, with the account as its target; a refused one is not.
        var records = await SystemRecordsAsync(rig);
        foreach (var action in new[] { "studio.identity.admin.user_disable", "studio.identity.admin.user_enable", "studio.identity.admin.user_sessions_end" })
        {
            records.Should().Contain(r => r.Action == action && r.TargetKind == "user" && r.TargetId == $"usr_{anaId:N}" && r.ActorId == $"usr_{opId:N}" && r.Outcome == "ok", action);
        }

        records.Count(r => r.Action == "studio.identity.admin.user_disable").Should().Be(2, "the two that succeeded, not the one without a forgery token nor the one of nobody");
    }

    [Fact]
    public async Task An_operator_does_not_lock_themselves_out_and_the_deployment_keeps_an_operator()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ana, anaId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Ana");
        var anaEmail = (await EmailOfAsync(rig, anaId))!;
        var (op, opId) = await OperatorAsync(rig);
        var opEmail = (await EmailOfAsync(rig, opId))!;

        foreach (var (method, path) in new[]
                 {
                     (HttpMethod.Post, $"{Users}/{opId}:disable"), (HttpMethod.Post, $"{Users}/{opId}:reset-mfa"),
                     (HttpMethod.Delete, $"{Users}/{opId}/operator"), (HttpMethod.Delete, $"{Users}/{opId}"),
                 })
        {
            var (refused, problem) = await op.SendAsync(method, path);
            refused.StatusCode.Should().Be(HttpStatusCode.Conflict, $"{method} {path}");
            problem.GetProperty("code").GetString().Should().Be("studio.user.own_account", $"{method} {path}");
        }

        (await op.SendAsync(HttpMethod.Get, $"{Users}/{opId}")).Body.GetProperty("isOperator").GetBoolean().Should().BeTrue();

        // Ana becomes an operator: her sessions end, and she signs in again as one.
        (await ana.SendAsync(HttpMethod.Get, Users)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (granted, view) = await op.SendAsync(HttpMethod.Put, $"{Users}/{anaId}/operator");
        granted.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        view.GetProperty("isOperator").GetBoolean().Should().BeTrue();
        (await ana.SendAsync(HttpMethod.Get, "/api/v1/me")).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a session carries what its person was at sign-in");
        (ana, _) = await WorkspaceRoutesTests.SignInAsync(rig, anaEmail);
        (await ana.SendAsync(HttpMethod.Get, Users)).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        // And takes it from the first operator, whose sessions end.
        var (revoked, demoted) = await ana.SendAsync(HttpMethod.Delete, $"{Users}/{opId}/operator");
        revoked.StatusCode.Should().Be(HttpStatusCode.OK, demoted.ToString());
        demoted.GetProperty("isOperator").GetBoolean().Should().BeFalse();
        (await op.SendAsync(HttpMethod.Get, Users)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (op, _) = await WorkspaceRoutesTests.SignInAsync(rig, opEmail);
        (await op.SendAsync(HttpMethod.Get, Users)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "no longer an operator");

        // The last active operator stays one, whoever asks: here a session opened while its person still was an operator.
        await WorkspaceRoutesTests.ExecuteAsync(rig, "UPDATE prism_studio.users SET is_operator = true WHERE id = @u", ("u", opId));
        (op, _) = await WorkspaceRoutesTests.SignInAsync(rig, opEmail);
        await WorkspaceRoutesTests.ExecuteAsync(rig, "UPDATE prism_studio.users SET is_operator = false WHERE id = @u", ("u", opId));
        foreach (var (method, path) in new[] { (HttpMethod.Delete, $"{Users}/{anaId}/operator"), (HttpMethod.Post, $"{Users}/{anaId}:disable"), (HttpMethod.Delete, $"{Users}/{anaId}") })
        {
            var (refused, problem) = await op.SendAsync(method, path);
            refused.StatusCode.Should().Be(HttpStatusCode.Conflict, $"{method} {path}");
            problem.GetProperty("code").GetString().Should().Be("studio.user.last_platform_admin", $"{method} {path}");
        }

        (await ana.SendAsync(HttpMethod.Get, Users)).Response.StatusCode.Should().Be(HttpStatusCode.OK, "nothing ended her session");
        var records = await SystemRecordsAsync(rig);
        records.Should().Contain(r => r.Action == "studio.identity.admin.operator_grant" && r.TargetId == $"usr_{anaId:N}" && r.ActorId == $"usr_{opId:N}");
        records.Should().Contain(r => r.Action == "studio.identity.admin.operator_revoke" && r.TargetId == $"usr_{opId:N}" && r.ActorId == $"usr_{anaId:N}");
        records.Should().NotContain(r => r.Action == "studio.identity.admin.user_delete" || r.Action == "studio.identity.admin.user_disable", "a refusal records nothing");
    }

    [Fact]
    public async Task The_operator_resets_the_second_factors_of_a_person_who_lost_them()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ana, anaId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Ana");
        var (op, opId) = await OperatorAsync(rig);
        await WorkspaceRoutesTests.ExecuteAsync(rig, """
            INSERT INTO prism_studio.user_passkeys (id, user_id, credential_id, public_key, name, created_at, sign_count, is_user_verified, is_backup_eligible, is_backed_up,
                                                    attestation_object, client_data_json)
            VALUES (gen_random_uuid(), @u, '\x01', '\x02', 'Laptop', now(), 0, true, false, false, '\x03', '\x04')
            """, ("u", anaId));

        var before = (await op.SendAsync(HttpMethod.Get, $"{Users}/{anaId}")).Body.GetProperty("mfa");
        before.GetProperty("enrolled").GetBoolean().Should().BeTrue();
        before.GetProperty("methods").EnumerateArray().Select(m => m.GetString()).Should().Equal("passkey");

        var (reset, view) = await op.SendAsync(HttpMethod.Post, $"{Users}/{anaId}:reset-mfa");
        reset.StatusCode.Should().Be(HttpStatusCode.OK, view.ToString());
        view.GetProperty("mfa").GetProperty("enrolled").GetBoolean().Should().BeFalse();
        view.GetProperty("mfa").GetProperty("methods").GetArrayLength().Should().Be(0);
        view.GetProperty("sessions").GetInt32().Should().Be(0);
        (await ana.SendAsync(HttpMethod.Get, "/api/v1/me")).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the account's sessions end with its second factors");
        (await op.SendAsync(HttpMethod.Post, $"{Users}/{Guid.NewGuid()}:reset-mfa")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await SystemRecordsAsync(rig)).Should().ContainSingle(r => r.Action == "studio.identity.admin.user_mfa_reset")
            .Which.Should().Match<AuditEntry>(r => r.TargetId == $"usr_{anaId:N}" && r.ActorId == $"usr_{opId:N}");
    }

    [Fact]
    public async Task The_operator_deletes_an_account_but_not_the_only_owner_of_a_workspace()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (olu, oluId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Olu");
        var oluEmail = (await EmailOfAsync(rig, oluId))!;
        var (_, anaId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Ana");
        await WorkspaceRoutesTests.MemberAsync(rig, oluId, "owner");
        await WorkspaceRoutesTests.MemberAsync(rig, anaId, "admin");
        var (op, opId) = await OperatorAsync(rig);

        var (refused, problem) = await op.SendAsync(HttpMethod.Delete, $"{Users}/{oluId}");
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be("studio.account.owns_workspaces");
        problem.GetProperty("detail").GetString().Should().Contain("\"acme\"");
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.outbox_messages WHERE type = 'identity.user_deleted'")).Should().Be(0, "a refused deletion announces nothing");
        (await olu.SendAsync(HttpMethod.Get, "/api/v1/me")).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        // With another owner, the account goes: it stops at once, and its deletion is announced so that the person is erased in their workspaces.
        await WorkspaceRoutesTests.ExecuteAsync(rig, "UPDATE prism_studio.workspace_members SET role = 'owner' WHERE workspace_id = 'acme' AND user_id = @u", ("u", anaId));
        var (deleted, body) = await op.SendAsync(HttpMethod.Delete, $"{Users}/{oluId}");
        deleted.StatusCode.Should().Be(HttpStatusCode.NoContent, body.ToString());
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.outbox_messages WHERE type = 'identity.user_deleted' AND workspace_id IS NULL AND payload->>'userId' = @u",
            ("u", oluId.ToString("D")))).Should().Be(1);
        (await olu.SendAsync(HttpMethod.Get, "/api/v1/me")).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await TrySignInAsync(rig, oluEmail)).Should().Be(HttpStatusCode.Unauthorized);

        (await op.SendAsync(HttpMethod.Get, $"{Users}/{oluId}")).Body.GetProperty("state").GetString().Should().Be("deleted");
        (await ItemsAsync(op, Users)).Select(i => i.GetProperty("id").GetGuid()).Should().NotContain(oluId, "the list leaves deleted accounts out unless asked");
        (await ItemsAsync(op, $"{Users}?state=deleted")).Select(i => i.GetProperty("id").GetGuid()).Should().Equal(oluId);

        // A deleted account is changed no more.
        (await op.SendAsync(HttpMethod.Delete, $"{Users}/{oluId}")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await op.SendAsync(HttpMethod.Post, $"{Users}/{oluId}:enable")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await op.SendAsync(HttpMethod.Put, $"{Users}/{oluId}/operator")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.outbox_messages WHERE type = 'identity.user_deleted'")).Should().Be(1);

        (await SystemRecordsAsync(rig)).Should().ContainSingle(r => r.Action == "studio.identity.admin.user_delete")
            .Which.Should().Match<AuditEntry>(r => r.TargetKind == "user" && r.TargetId == $"usr_{oluId:N}" && r.ActorId == $"usr_{opId:N}");
    }

    [Fact]
    public async Task A_deleted_accounts_row_gives_up_its_address_once_the_person_is_erased_in_their_workspaces_and_the_address_registers_again()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (_, oluId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Olu");
        var oluEmail = (await EmailOfAsync(rig, oluId))!;
        var (ana, anaId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Ana");
        var anaEmail = (await EmailOfAsync(rig, anaId))!;
        var (_, loneId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Lone");
        await WorkspaceRoutesTests.MemberAsync(rig, oluId, "builder");
        await WorkspaceRoutesTests.MemberAsync(rig, anaId, "admin");
        var (op, _) = await OperatorAsync(rig);

        // An administrator's request to delete a member's data in the workspace is no deletion of the account: the row keeps its address.
        var (asked, request) = await ana.SendAsync(HttpMethod.Post, "/api/v1/workspaces/acme/privacy/requests", new { subject = $"user:{anaId:D}", kind = "delete" });
        asked.StatusCode.Should().Be(HttpStatusCode.Accepted, request.ToString());
        await RunPrivacyAsync(rig);
        (await EmailOfAsync(rig, anaId)).Should().Be(anaEmail);

        // A deleted account keeps its address until the person is erased in their workspaces, then gives it up with the name; the id stays.
        (await op.SendAsync(HttpMethod.Delete, $"{Users}/{oluId}")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await EmailOfAsync(rig, oluId)).Should().Be(oluEmail, "the erasure has not run yet");
        var outbox = ActivatorUtilities.CreateInstance<Prism.Studio.Stores.PostgreSql.OutboxDispatcher>(rig.App.Services);
        await outbox.DispatchOnceAsync(Ct);
        await RunPrivacyAsync(rig);
        (await EmailOfAsync(rig, oluId)).Should().Be($"deleted-{oluId:N}@deleted.invalid");
        var (_, erased) = await op.SendAsync(HttpMethod.Get, $"{Users}/{oluId}");
        erased.GetProperty("state").GetString().Should().Be("deleted");
        erased.ToString().Should().NotContain(oluEmail).And.NotContain("Olu");
        (await CountAsync(rig, "SELECT count(*) FROM prism_studio.workspace_members WHERE user_id = @u", ("u", oluId))).Should().Be(0);

        // The address registers again, as a new account.
        var (_, again) = await WorkspaceRoutesTests.SignUpAsync(rig, "Olu", oluEmail);
        again.Should().NotBe(oluId);

        // A person in no workspace has nothing to erase there: the row is erased when the deletion is announced.
        (await op.SendAsync(HttpMethod.Delete, $"{Users}/{loneId}")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await outbox.DispatchOnceAsync(Ct);
        (await EmailOfAsync(rig, loneId)).Should().Be($"deleted-{loneId:N}@deleted.invalid");
    }

    // The privacy worker, run until it has nothing left to take.
    private static async Task RunPrivacyAsync(ServerRig rig)
    {
        var worker = rig.App.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<Prism.Studio.Workspaces.Retention.PrivacyWorker>().Single();
        while (await worker.RunOnceAsync(Ct) > 0)
        {
        }
    }

    /// <summary>An operator, signed in as one: an account made an operator and signed in again, since a session carries what its person was.</summary>
    internal static async Task<(Browser Browser, Guid Id)> OperatorAsync(ServerRig rig, string name = "Operator")
    {
        var (_, id) = await WorkspaceRoutesTests.SignUpAsync(rig, name);
        await WorkspaceRoutesTests.ExecuteAsync(rig, "UPDATE prism_studio.users SET is_operator = true WHERE id = @u", ("u", id));
        return await WorkspaceRoutesTests.SignInAsync(rig, (await EmailOfAsync(rig, id))!);
    }

    /// <summary>The records of the system chain, where a change of an account goes: an account belongs to no workspace.</summary>
    internal static async Task<List<AuditEntry>> SystemRecordsAsync(ServerRig rig)
    {
        var reader = new Principal(ServerRig.Acme, "user:ada", PrincipalKind.User).WithPermissions(["audit.read"]);
        return [.. (await rig.Agents.QueryAuditAsync(reader, new AuditQuery { System = true, Limit = 500 }, Ct)).Records.Select(r => r.Entry)];
    }

    // A null is left out of an answer.
    private static string? NextCursor(JsonElement page) => page.TryGetProperty("nextCursor", out var cursor) ? cursor.GetString() : null;

    private static async Task<List<JsonElement>> ItemsAsync(Browser browser, string path)
    {
        var (response, page) = await browser.SendAsync(HttpMethod.Get, path);
        response.StatusCode.Should().Be(HttpStatusCode.OK, page.ToString());
        return [.. page.GetProperty("items").EnumerateArray()];
    }

    private static async Task<HttpStatusCode> TrySignInAsync(ServerRig rig, string email)
    {
        var browser = new Browser(rig.Client);
        await browser.SendAsync(HttpMethod.Get, "/api/v1/auth/options");
        return (await browser.SendAsync(HttpMethod.Post, "/api/v1/auth/sign-in", new { email, password = "a long enough passphrase" })).Response.StatusCode;
    }

    internal static async Task<string?> EmailOfAsync(ServerRig rig, Guid user) =>
        (string?)await ScalarAsync(rig, "SELECT email::text FROM prism_studio.users WHERE id = @u", ("u", user));

    private static async Task<long> CountAsync(ServerRig rig, string sql, params (string Name, object Value)[] parameters) => (long)(await ScalarAsync(rig, sql, parameters))!;

    private static async Task<object?> ScalarAsync(ServerRig rig, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("SELECT set_config('prism.system_scope', 'on', true)", connection, tx))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }

        await using var command = new NpgsqlCommand(sql, connection, tx);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteScalarAsync(Ct);
    }
}
