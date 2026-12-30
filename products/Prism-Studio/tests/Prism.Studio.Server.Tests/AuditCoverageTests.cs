using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Planes;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T4.8: every route that changes state either writes the record the table of L08, section 7, names, or is one whose record a component's
/// own trail holds; a new state-changing route without a case here fails the first test. No record holds a secret's value or a document's
/// content.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Security")]
public sealed class AuditCoverageTests(PostgreSqlFixture postgres)
{
    private const string Marker = "s3cr3t-audit-marker-41";

    private const string Ws = "/api/v1/workspaces/{workspace}";

    /// <summary>Each state-changing route: the action it records, or why it records none of Studio's.</summary>
    private static readonly Dictionary<string, (string? Action, string? Reason)> Cases = new(StringComparer.Ordinal)
    {
        [$"PUT {Ws}/policy"] = ("studio.policy.changed", null),
        [$"DELETE {Ws}"] = ("studio.workspace.deleted", null),
        [$"POST {Ws}/keys"] = ("studio.key.created", null),
        [$"DELETE {Ws}/keys/{{id:guid}}"] = ("studio.key.revoked", null),
        [$"POST {Ws}/embed-tokens"] = ("studio.key.created", null),
        [$"DELETE {Ws}/embed-tokens/{{id:guid}}"] = ("studio.key.revoked", null),
        [$"PUT {Ws}/secrets/{{name}}"] = ("studio.secret.set", null),
        [$"DELETE {Ws}/secrets/{{name}}"] = ("studio.secret.deleted", null),
        [$"POST {Ws}/apps/{{app}}/runs"] = (null, "Prism-Agents records the run and each of its steps in the workspace's chain"),
        // Apps and their live versions (T9.3).
        [$"POST {Ws}/apps"] = ("studio.app.created", null),
        [$"PATCH {Ws}/apps/{{app}}"] = ("studio.app.disabled", null),
        [$"DELETE {Ws}/apps/{{app}}"] = ("studio.app.deleted", null),
        [$"PUT {Ws}/apps/{{app}}/live"] = ("studio.app.live_changed", null),
        // Schedules, webhooks, events and outbound webhooks (T9.4).
        [$"POST {Ws}/apps/{{app}}/schedules"] = ("studio.schedule.created", null),
        [$"PATCH {Ws}/apps/{{app}}/schedules/{{schedule:guid}}"] = ("studio.schedule.changed", null),
        [$"DELETE {Ws}/apps/{{app}}/schedules/{{schedule:guid}}"] = ("studio.schedule.deleted", null),
        [$"PUT {Ws}/apps/{{app}}/webhook"] = ("studio.webhook.created", null),
        [$"DELETE {Ws}/apps/{{app}}/webhook"] = ("studio.webhook.deleted", null),
        [$"POST {Ws}/apps/{{app}}/webhook:rotate"] = ("studio.webhook.rotated", null),
        [$"PUT {Ws}/apps/{{app}}/event"] = ("studio.app.event_changed", null),
        [$"POST {Ws}/webhook-subscriptions"] = ("studio.webhook_subscription.created", null),
        [$"PATCH {Ws}/webhook-subscriptions/{{id:guid}}"] = ("studio.webhook_subscription.changed", null),
        [$"DELETE {Ws}/webhook-subscriptions/{{id:guid}}"] = ("studio.webhook_subscription.deleted", null),
        [$"POST {Ws}/webhook-subscriptions/{{id:guid}}:rotate"] = ("studio.webhook_subscription.rotated", null),
        ["POST /api/v1/hooks/apps/{token}"] = (null, "another system's call starts a run as the app, which Prism-Agents or Prism AI Workflow records; the call is kept in the webhook's log"),
        ["PUT /api/v1/hooks/apps/{token}"] = (null, "another system's call starts a run as the app, which Prism-Agents or Prism AI Workflow records; the call is kept in the webhook's log"),
        ["PATCH /api/v1/hooks/apps/{token}"] = (null, "another system's call starts a run as the app, which Prism-Agents or Prism AI Workflow records; the call is kept in the webhook's log"),
        ["DELETE /api/v1/hooks/apps/{token}"] = (null, "another system's call starts a run as the app, which Prism-Agents or Prism AI Workflow records; the call is kept in the webhook's log"),
        [$"POST {Ws}/runs/{{run}}/cancel"] = (null, "Prism-Agents records run.cancel with the caller"),
        [$"POST {Ws}/runs/{{run}}/suspend"] = (null, "Prism-Agents records run.suspend with the caller"),
        [$"POST {Ws}/runs/{{run}}/resume"] = (null, "Prism-Agents records run.resume with the caller"),
        [$"POST {Ws}/runs/{{run}}/inputs/{{requestId}}"] = (null, "Prism-Agents records the answer with the person who gave it"),
        [$"POST {Ws}/apps/{{app}}/sessions/{{session}}/messages"] = (null, "a turn is a run, which Prism-Agents or Prism AI Workflow records with each of its steps; an answer is recorded with the person who gave it"),
        ["POST /openai/v1/chat/completions"] = (null, "a completion of the OpenAI form is a run of the app, which Prism-Agents or Prism AI Workflow records with each of its steps"),
        ["POST /openai/v1/responses"] = (null, "a response of the OpenAI form is a run of the app, which Prism-Agents or Prism AI Workflow records with each of its steps"),
        [$"POST {Ws}/apps/{{app}}/sessions/{{session:guid}}:cancel"] = (null, "Prism-Agents records run.cancel with the caller"),
        [$"POST {Ws}/apps/{{app}}/sessions/{{session:guid}}/feedback"] = (null, "a person's rating of an answer in their own conversation, kept on the message"),
        [$"PATCH {Ws}/apps/{{app}}/sessions/{{session:guid}}"] = (null, "a person's own conversation: its title and whether it is pinned"),
        [$"DELETE {Ws}/apps/{{app}}/sessions/{{session:guid}}"] = (null, "a person deletes their own conversation; Prism-Agents records data.delete of its session"),
        [$"POST {Ws}/apps/{{app}}/attachments"] = (null, "a file for the person's own next turn, kept with their conversation and deleted with it"),
        [$"POST {Ws}/policy:preview"] = (null, "a preview reads the live versions' plans and saves nothing; the change itself is recorded when it is saved"),
        [$"POST {Ws}/runs/{{run}}/rerun"] = (null, "a new run, or a flow taken up again, which Prism-Agents or Prism AI Workflow records with the caller as it records a start"),
        // The public routes of shared and embedded apps (T9.2): a visitor's, under an embed token.
        ["POST /api/v1/public/apps/{token}/messages"] = (null, "a visitor's turn is a run, which Prism-Agents or Prism AI Workflow records with each of its steps as the app's principal"),
        ["POST /api/v1/public/apps/{token}/attachments"] = (null, "a file for the visitor's own next turn, kept with their conversation and deleted with it"),
        ["POST /api/v1/public/apps/{token}/sessions/{session:guid}/feedback"] = (null, "a visitor's rating of an answer in their own conversation, kept on the message"),
        ["POST /api/v1/public/apps/{token}/sessions/{session:guid}:cancel"] = (null, "Prism-Agents records run.cancel with the app's principal"),
        // Channels (T9.6).
        [$"POST {Ws}/channels"] = ("studio.channel.created", null),
        [$"PUT {Ws}/channels/{{channel:guid}}"] = ("studio.channel.changed", null),
        [$"DELETE {Ws}/channels/{{channel:guid}}"] = ("studio.channel.deleted", null),
        [$"POST {Ws}/channels/{{channel:guid}}:enable"] = ("studio.channel.enabled", null),
        [$"POST {Ws}/channels/{{channel:guid}}:disable"] = ("studio.channel.disabled", null),
        ["POST /api/v1/hooks/channels/{channel:guid}"] = (null, "a platform's message, verified by its platform; the run it starts is recorded by Prism-Agents or Prism AI Workflow with each of its steps"),
        [$"POST {Ws}/inbox/{{id}}/decision"] = (null, "Prism-Agents records approval.decide with the decider"),
        [$"POST {Ws}/inbox/{{id}}/answer"] = (null, "Prism-Agents records the answer with the person who gave it"),
        // The retention and a person's requests (T11.6).
        [$"PUT {Ws}/retention"] = ("studio.retention.changed", null),
        [$"POST {Ws}/privacy/requests"] = ("studio.privacy.requested", null),
        // Evaluation sets, their cases and runs, and the gate of an app's live version (T11.5).
        [$"POST {Ws}/evaluation-sets"] = ("studio.evaluation.set_created", null),
        [$"PATCH {Ws}/evaluation-sets/{{set}}"] = ("studio.evaluation.set_changed", null),
        [$"DELETE {Ws}/evaluation-sets/{{set}}"] = ("studio.evaluation.set_deleted", null),
        [$"POST {Ws}/evaluation-sets/{{set}}/cases"] = ("studio.evaluation.cases_changed", null),
        [$"DELETE {Ws}/evaluation-sets/{{set}}/cases/{{key}}"] = ("studio.evaluation.cases_changed", null),
        [$"PUT {Ws}/evaluation-sets/{{set}}/cases/{{key}}"] = ("studio.evaluation.cases_changed", null),
        [$"POST {Ws}/evaluation-sets/{{set}}/cases:import"] = ("studio.evaluation.cases_changed", null),
        [$"POST {Ws}/evaluation-sets/{{set}}/cases:from-run"] = ("studio.evaluation.cases_changed", null),
        [$"POST {Ws}/evaluation-sets/{{set}}/runs"] = ("studio.evaluation.run_started", null),
        [$"POST {Ws}/evaluation-sets/{{set}}/runs/{{run:guid}}:cancel"] = ("studio.evaluation.run_cancelled", null),
        // A person's own notifications of the inbox (T11.2).
        [$"POST {Ws}/notifications:read"] = (null, "a person marks their own notifications seen, which changes nothing anyone else sees"),
        [$"PUT {Ws}/notifications/settings"] = (null, "a person's own choice of whether the inbox emails them"),
        [$"POST {Ws}/tools"] = ("studio.catalogue.changed", null),
        [$"PUT {Ws}/tools/{{slug}}"] = ("studio.catalogue.changed", null),
        [$"DELETE {Ws}/tools/{{slug}}"] = ("studio.catalogue.changed", null),
        [$"POST {Ws}/tools/{{slug}}:enable"] = ("studio.catalogue.changed", null),
        [$"POST {Ws}/tools/{{slug}}:disable"] = ("studio.catalogue.changed", null),
        [$"POST {Ws}/tools/{{slug}}:test"] = (null, "a trial call that changes nothing of the workspace; its answer holds no secret"),
        [$"POST {Ws}/tools:from-openapi"] = (null, "keeps a description as a blob to choose operations from; the tools registered from it are recorded"),
        [$"PUT {Ws}/tool-credentials/{{name}}"] = ("studio.secret.set", null),
        [$"DELETE {Ws}/tool-credentials/{{name}}"] = ("studio.secret.deleted", null),
        [$"POST {Ws}/tool-credentials/{{name}}:test"] = (null, "a trial call through a tool that changes nothing of the workspace; its answer holds no secret"),
        [$"POST {Ws}/mcp-servers"] = ("studio.catalogue.changed", null),
        [$"PUT {Ws}/mcp-servers/{{server}}"] = ("studio.catalogue.changed", null),
        [$"DELETE {Ws}/mcp-servers/{{server}}"] = ("studio.catalogue.changed", null),
        [$"POST {Ws}/mcp-servers/{{server}}:enable"] = ("studio.catalogue.changed", null),
        [$"POST {Ws}/mcp-servers/{{server}}:disable"] = ("studio.catalogue.changed", null),
        [$"POST {Ws}/mcp-servers/{{server}}:refresh"] = (null, "reads the server's list and keeps it; no agent sees it until it is accepted, which is recorded"),
        [$"POST {Ws}/mcp-servers/{{server}}:accept-tools"] = ("studio.mcp.tools_accepted", null),
        [$"PUT {Ws}/guardrails/{{slug}}"] = ("studio.catalogue.changed", null),
        [$"PUT {Ws}/sandboxes/{{slug}}"] = ("studio.catalogue.changed", null),
        [$"DELETE {Ws}/sandboxes/{{slug}}"] = ("studio.catalogue.changed", null),
        [$"POST {Ws}/sandboxes/{{slug}}:probe"] = (null, "reads only: what isolation the provider gives"),
        [$"POST {Ws}/sandboxes/{{slug}}:run"] = (null, "a trial in a sandbox that keeps nothing and changes nothing of the workspace"),
        [$"POST {Ws}/skills:import"] = ("studio.catalogue.changed", null),
        [$"POST {Ws}/skills/{{skill}}/versions"] = ("studio.catalogue.changed", null),
        [$"DELETE {Ws}/skills/{{skill}}"] = ("studio.catalogue.changed", null),
        [$"DELETE {Ws}/skills/{{skill}}/versions/{{number:int}}"] = ("studio.catalogue.changed", null),
        [$"POST {Ws}/prompts/{{slug}}/versions"] = (null, "a prompt's versions are their own record, each kept with who wrote it and when"),
        [$"POST {Ws}/prompts:draft"] = (null, "saves nothing; Prism Gateway's ledger records the call under studio.prompt.assist"),
        [$"POST {Ws}/prompts:improve"] = (null, "saves nothing; Prism Gateway's ledger records the call under studio.prompt.assist"),
        // Models and the playground (T8.1): the settings are Prism Gateway's, whose own trail records each version as well.
        [$"PUT {Ws}/models/settings"] = ("studio.model_settings.changed", null),
        [$"PUT {Ws}/models/quotas"] = ("studio.model_settings.changed", null),
        [$"POST {Ws}/models/connections/{{name}}:check"] = (null, "reads only: whether the provider answers with the workspace's credential"),
        [$"POST {Ws}/playground/completions"] = (null, "saves nothing; Prism Gateway's ledger records each call under studio.playground"),
        [$"POST {Ws}/audit:verify"] = (null, "reads only: whether the audit chain is intact"),
        // Context bindings and the forwarding of the Context area (T10.1).
        [$"POST {Ws}/context-bindings"] = ("studio.catalogue.changed", null),
        [$"PATCH {Ws}/context-bindings/{{binding}}"] = ("studio.catalogue.changed", null),
        [$"DELETE {Ws}/context-bindings/{{binding}}"] = ("studio.catalogue.changed", null),
        [$"POST {Ws}/context-bindings/{{binding}}:check"] = (null, "reads Prism-RAG's health and version, and records only the binding's state"),
        [$"POST {Ws}/context/{{binding}}/{{**path}}"] = (null, "Prism-RAG records each change in its own trail, as the person whose token it validated"),
        [$"PUT {Ws}/context/{{binding}}/{{**path}}"] = (null, "Prism-RAG records each change in its own trail, as the person whose token it validated"),
        [$"PATCH {Ws}/context/{{binding}}/{{**path}}"] = (null, "Prism-RAG records each change in its own trail, as the person whose token it validated"),
        [$"DELETE {Ws}/context/{{binding}}/{{**path}}"] = (null, "Prism-RAG records each change in its own trail, as the person whose token it validated"),
        [$"POST {Ws}/audit:export"] = (null, "copies records the audit trail already holds into a file for its administrators; it changes no record"),

        // Workspaces, members and invitations (T4.2).
        ["POST /api/v1/workspaces"] = (null, "the saga records studio.workspace.created when the components have the workspace"),
        [$"PATCH {Ws}"] = (null, "the workspace's name"),
        [$"POST {Ws}/provisioning:retry"] = (null, "asks the saga to try again now; it changes no state"),
        [$"PATCH {Ws}/members/{{member}}"] = ("studio.member.role_changed", null),
        [$"DELETE {Ws}/members/{{member}}"] = ("studio.member.removed", null),
        [$"POST {Ws}/invitations"] = ("studio.invitation.sent", null),
        [$"DELETE {Ws}/invitations/{{invitation}}"] = ("studio.invitation.revoked", null),
        ["POST /api/v1/invitations:accept"] = ("studio.member.added", null),
        // Groups and grants (T4.3).
        [$"POST {Ws}/groups"] = ("studio.group.added", null),
        [$"PATCH {Ws}/groups/{{group}}"] = ("studio.group.changed", null),
        [$"DELETE {Ws}/groups/{{group}}"] = ("studio.group.removed", null),
        [$"POST {Ws}/grants"] = ("studio.grant.added", null),
        [$"DELETE {Ws}/grants/{{grant}}"] = ("studio.grant.removed", null),
        ["DELETE /api/v1/admin/workspaces/{workspace}"] = ("studio.workspace.deleted", null),
        ["POST /api/v1/admin/workspaces/{workspace}:suspend"] = ("studio.workspace.suspended", null),
        ["POST /api/v1/admin/workspaces/{workspace}:resume"] = ("studio.workspace.resumed", null),

        // The Identity module (T4.1): a person's account belongs to no workspace, so its records go to the system chain (IdentityEndpointSecurity).
        ["POST /api/v1/auth/sign-in"] = ("studio.signin", null),
        ["POST /api/v1/auth/mfa"] = ("studio.signin", null),
        ["POST /api/v1/auth/passkey"] = ("studio.signin", null),
        ["POST /api/v1/auth/sign-out"] = ("studio.signout", null),
        ["POST /api/v1/auth/passkey/options"] = (null, "starts a passkey's ceremony; the sign-in it leads to is recorded"),
        ["POST /api/v1/auth/forgot-password"] = (null, "sends an email; the reset it leads to is recorded"),
        ["POST /api/v1/auth/register"] = (null, "an account before its first sign-in, which is recorded; the address is not confirmed yet"),
        ["POST /api/v1/auth/password/reset"] = ("studio.identity.auth.password_reset", null),
        ["POST /api/v1/auth/email/confirm"] = (null, "confirms the address the account already has"),
        ["POST /api/v1/auth/email/resend"] = (null, "sends an email again"),
        ["POST /api/v1/auth/bootstrap"] = ("studio.identity.auth.bootstrap", null),
        ["PATCH /api/v1/me"] = (null, "the person's own name and language"),
        ["POST /api/v1/me/password"] = ("studio.identity.auth.password_change", null),
        ["DELETE /api/v1/me/sessions"] = ("studio.signout", null),
        ["DELETE /api/v1/me/sessions/{session}"] = ("studio.signout", null),
        ["POST /api/v1/me/mfa/totp"] = (null, "starts an authenticator's setup; its confirmation is recorded"),
        ["POST /api/v1/me/mfa/totp:confirm"] = ("studio.mfa.added", null),
        ["DELETE /api/v1/me/mfa/totp"] = ("studio.mfa.removed", null),
        ["POST /api/v1/me/mfa/recovery-codes"] = ("studio.identity.mfa.recovery_codes_regenerate", null),
        ["POST /api/v1/me/passkeys/options"] = (null, "starts a passkey's registration; the registration is recorded"),
        ["POST /api/v1/me/passkeys"] = ("studio.mfa.added", null),
        ["DELETE /api/v1/me/passkeys/{passkey:guid}"] = ("studio.mfa.removed", null),
        ["POST /api/v1/scim/v2/Users"] = ("studio.identity.scim.user_create", null),
        ["PUT /api/v1/scim/v2/Users/{id}"] = ("studio.identity.scim.user_update", null),
        ["PATCH /api/v1/scim/v2/Users/{id}"] = ("studio.identity.scim.user_update", null),
        ["DELETE /api/v1/scim/v2/Users/{id}"] = ("studio.identity.scim.user_delete", null),
        ["POST /api/v1/scim/v2/Groups"] = ("studio.identity.scim.group_create", null),
        ["PUT /api/v1/scim/v2/Groups/{id}"] = ("studio.identity.scim.group_update", null),
        ["PATCH /api/v1/scim/v2/Groups/{id}"] = ("studio.identity.scim.group_update", null),
        ["DELETE /api/v1/scim/v2/Groups/{id}"] = ("studio.identity.scim.group_delete", null),
        ["POST /api/v1/admin/scim/tokens"] = ("studio.identity.admin.scim_token_create", null),
        ["DELETE /api/v1/admin/scim/tokens/{tokenId}"] = ("studio.identity.admin.scim_token_revoke", null),
        // The operator's administration of accounts: each record's own test is AdminUserRoutesTests.
        ["POST /api/v1/admin/users/{user}:disable"] = ("studio.identity.admin.user_disable", null),
        ["POST /api/v1/admin/users/{user}:enable"] = ("studio.identity.admin.user_enable", null),
        ["POST /api/v1/admin/users/{user}:reset-mfa"] = ("studio.identity.admin.user_mfa_reset", null),
        ["POST /api/v1/admin/users/{user}:end-sessions"] = ("studio.identity.admin.user_sessions_end", null),
        ["PUT /api/v1/admin/users/{user}/operator"] = ("studio.identity.admin.operator_grant", null),
        ["DELETE /api/v1/admin/users/{user}/operator"] = ("studio.identity.admin.operator_revoke", null),
        ["DELETE /api/v1/admin/users/{user}"] = ("studio.identity.admin.user_delete", null),
        ["POST /api/v1/workspaces/{workspace}/solutions"] = ("studio.solution.created", null),
        ["PATCH /api/v1/workspaces/{workspace}/solutions/{solution}"] = ("studio.solution.renamed", null),
        ["DELETE /api/v1/workspaces/{workspace}/solutions/{solution}"] = ("studio.solution.deleted", null),
        ["POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs"] = ("studio.design.created", null),
        ["PATCH /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}"] = (null, "a design's own name and description; what it does is recorded at publication"),
        ["DELETE /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}"] = ("studio.design.deleted", null),
        ["PUT /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft"] = (null, "a draft's save, kept in its history; what is published is recorded"),
        ["POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:validate"] = (null, "a check, whose findings are kept beside the draft"),
        ["POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:sample"] = (null, "a trial of a context layer's draft on a sample in Prism-RAG, which keeps nothing of it; it changes nothing of the workspace"),
        ["POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:try-retrieval"] = (null, "a trial of a context layer's draft on a question in Prism-RAG, which keeps nothing of it; it changes nothing of the workspace"),
        ["POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:lock"] = (null, "a lock of editing, told to the draft's events"),
        ["POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:unlock"] = (null, "a lock of editing, told to the draft's events"),
        ["POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:publish"] = ("studio.design.published", null),
        ["POST /api/v1/workspaces/{workspace}/solutions/{solution}/releases"] = ("studio.design.published", null),
        ["POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:activate"] = ("studio.context.activated", null),
        // Packages (T12.1).
        ["POST /api/v1/workspaces/{workspace}/solutions/{solution}:export"] = ("studio.solution.exported", null),
        ["POST /api/v1/workspaces/{workspace}/solutions:import"] = ("studio.solution.imported", null),
        ["POST /api/v1/workspaces/{workspace}/package:export"] = ("studio.workspace.exported", null),
        ["POST /api/v1/workspaces/{workspace}/package:import"] = ("studio.solution.imported", null),
        ["POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}:export-workflow"] = ("studio.design.exported", null),
        // The gallery (T12.2).
        ["POST /api/v1/workspaces/{workspace}/gallery"] = ("studio.template.added", null),
        ["DELETE /api/v1/workspaces/{workspace}/gallery/{template}"] = ("studio.template.removed", null),
        ["POST /api/v1/workspaces/{workspace}/solutions:from-template"] = ("studio.solution.imported", null),
        ["POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft:run"] = (null, "a test publication that expires and a test run, which Prism-Agents records with the mode test"),
        ["POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/draft/nodes/{node}:run"] = (null, "a test publication of the node cut out, which expires, and a test run, which Prism AI Workflow records with the mode test"),
        ["POST /api/v1/workspaces/{workspace}/solutions/{solution}/designs/{design}/versions/{number:int}:restore"] = (null, "a draft's save, kept in its history; what is published is recorded"),
    };

    [Fact]
    public async Task Every_state_changing_route_has_a_case()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var routes = rig.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Select(m => $"{m} {e.RoutePattern.RawText!.TrimEnd('/')}"))
            .Where(r => r.Split(' ')[0] is "POST" or "PUT" or "DELETE" or "PATCH")
            .Distinct()
            .ToList();

        routes.Should().NotBeEmpty();
        routes.Where(r => !Cases.ContainsKey(r)).Should().BeEmpty("a route that changes state needs a case: the action it records, or why it records none");
        Cases.Keys.Where(c => !routes.Contains(c)).Should().BeEmpty("a case names a route that exists");
    }

    [Fact]
    public async Task Each_route_with_an_action_writes_its_record_and_no_record_holds_a_secret()
    {
        await using var rig = await ServerRig.CreateAsync(postgres, configure: s => s.AddSingleton<IContextPlane>(new Prism.Studio.Testing.FakeContextPlane()));
        var plain = await rig.AppIdAsync("plain");

        await Expect(rig, "studio.policy.changed", HttpMethod.Put, "policy", ServerRig.Admin, new { tools = new { maxRisk = "StateChanging" } });
        var key = await Expect(rig, "studio.key.created", HttpMethod.Post, "keys", ServerRig.Admin, new { name = "ci" });
        await Expect(rig, "studio.key.revoked", HttpMethod.Delete, $"keys/{key.GetProperty("credential").GetProperty("id").GetString()}", ServerRig.Admin);
        var token = await Expect(rig, "studio.key.created", HttpMethod.Post, "embed-tokens", ServerRig.Builder, new { app = plain, name = "shop", origins = new[] { "https://shop.example" } });
        await Expect(rig, "studio.key.revoked", HttpMethod.Delete, $"embed-tokens/{token.GetProperty("credential").GetProperty("id").GetString()}", ServerRig.Builder);
        await Expect(rig, "studio.secret.set", HttpMethod.Put, "secrets/orders-api", ServerRig.Admin, new { value = Marker });
        await Expect(rig, "studio.secret.rotated", HttpMethod.Put, "secrets/orders-api", ServerRig.Admin, new { value = Marker + "-2" });
        await Expect(rig, "studio.secret.deleted", HttpMethod.Delete, "secrets/orders-api", ServerRig.Admin);
        await Expect(rig, "studio.catalogue.changed", HttpMethod.Post, "tools", ServerRig.Admin, new { slug = "orders", request = new { method = "GET", url = "https://orders.example/" } });
        await Expect(rig, "studio.catalogue.changed", HttpMethod.Delete, "tools/orders", ServerRig.Admin);
        await Expect(rig, "studio.secret.set", HttpMethod.Put, "tool-credentials/orders-key", ServerRig.Admin, new { kind = "bearer", value = Marker });
        await Expect(rig, "studio.secret.deleted", HttpMethod.Delete, "tool-credentials/orders-key", ServerRig.Admin);
        rig.Agents.McpServers[McpServerRoutesTests.Url] = [new McpToolInfo("find_customer", "ReadOnly") { Description = "Finds a customer." }];
        await Expect(rig, "studio.catalogue.changed", HttpMethod.Post, "mcp-servers", ServerRig.Admin, new { slug = "crm", url = McpServerRoutesTests.Url, headerValues = new { Authorization = Marker } });
        (await rig.SendAsync(HttpMethod.Post, "mcp-servers/crm:refresh", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        await Expect(rig, "studio.mcp.tools_accepted", HttpMethod.Post, "mcp-servers/crm:accept-tools", ServerRig.Admin, new { tools = new[] { "find_customer" } });
        await Expect(rig, "studio.catalogue.changed", HttpMethod.Delete, "mcp-servers/crm", ServerRig.Admin);
        await Expect(rig, "studio.catalogue.changed", HttpMethod.Put, "sandboxes/py", ServerRig.Admin, new { isolation = "UserSpaceKernel" });
        await Expect(rig, "studio.catalogue.changed", HttpMethod.Delete, "sandboxes/py", ServerRig.Admin);
        await Expect(rig, "studio.catalogue.changed", HttpMethod.Post, "context-bindings", ServerRig.Admin, new { id = "main", name = "Main", mode = "inprocess" });
        await Expect(rig, "studio.catalogue.changed", HttpMethod.Patch, "context-bindings/main", ServerRig.Admin, new { name = "Main knowledge" });
        await Expect(rig, "studio.catalogue.changed", HttpMethod.Delete, "context-bindings/main", ServerRig.Admin);
        // The gallery (T12.2): a solution from a template, and a template of the workspace's own added from its package and removed.
        await Expect(rig, "studio.solution.imported", HttpMethod.Post, "solutions:from-template", ServerRig.Admin, new { template = "supervised-team", name = "Audited", slug = "audited" });
        var exported = await Expect(rig, "studio.solution.exported", HttpMethod.Post, "solutions/audited:export", ServerRig.Admin, new { });
        await Expect(rig, "studio.template.added", HttpMethod.Post, "gallery", ServerRig.Admin, new { blob = exported.GetProperty("result").GetProperty("blob").GetString() });
        await Expect(rig, "studio.template.removed", HttpMethod.Delete, "gallery/audited", ServerRig.Admin);
        await Expect(rig, "studio.workspace.deleted", HttpMethod.Delete, "/api/v1/workspaces/acme", ServerRig.OwnerKey);

        var records = await rig.Agents.QueryAuditAsync(Reader(), new AuditQuery { Limit = 500 }, TestContext.Current.CancellationToken);
        var text = JsonSerializer.Serialize(records);
        text.Should().NotContain(Marker, "a record never holds a secret's value");
        text.Should().NotContain(key.GetProperty("value").GetString()!, "nor a key's");
        var policy = records.Records.Single(r => r.Entry.Action == "studio.policy.changed").Entry;
        policy.Details.Should().ContainKeys("version", "patch");
        policy.Details["patch"].Should().Contain("/tools/maxRisk");
        records.Records.Should().OnlyContain(r => r.Entry.ActorId.Length > 0 && r.Entry.TargetId.Length > 0);
    }

    private static async Task<JsonElement> Expect(ServerRig rig, string action, HttpMethod method, string path, string key, object? body = null)
    {
        var before = (await rig.Agents.QueryAuditAsync(Reader(), new AuditQuery { Limit = 500 }, TestContext.Current.CancellationToken)).Records.Count(r => r.Entry.Action == action);
        var (response, json) = await rig.SendAsync(method, path, key, body);
        ((int)response.StatusCode).Should().BeLessThan(300, $"{method} {path}");
        (await rig.Agents.QueryAuditAsync(Reader(), new AuditQuery { Limit = 500 }, TestContext.Current.CancellationToken)).Records.Count(r => r.Entry.Action == action)
            .Should().Be(before + 1, $"{method} {path} records {action}");
        return json;
    }

    private static Principal Reader() => new Principal(ServerRig.Acme, "user:ada", PrincipalKind.User).WithPermissions(["audit.read"]);
}
