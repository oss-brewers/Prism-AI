# Penetration test

**Level:** Advanced · **Status:** Planned — the scope, the test tenant and the fix-and-retest cycle are ready; the independent test itself (NFR-SEC-017, exit criterion E3-5) has not been run

## In short

Before general availability an independent tester attacks a deployment of Prism-RAG built from the release candidate,
and no high or critical finding may stay open (NFR-SEC-017). This page is the brief for that test: what is in scope,
how the test tenant is set up, what the tester is given, and how findings are fixed and retested. The test cannot be run
from the repository: it needs an outside party, an environment of its own, and a contract.

## Scope

| Area | In scope | Notes |
|---|---|---|
| API host | Every route of `/api/v1`, the OpenAI-compatible API (`/openai/v1`), the MCP server (`/mcp`), the external retrieval API, `/health/*`, `/openapi/v1.json` | The description at `/openapi/v1.json` lists the routes; the authorization matrix (`AuthorizationMatrixTests`) lists what each requires |
| Web client | The signed-in application, the sign-in and registration pages, the public pages and the embed widget | Content security policy, framing, XSS through model output and documents |
| Authentication | Local accounts, sessions, anti-forgery, API keys, embed tokens, external sign-in with one OIDC provider, password reset and email confirmation | |
| Tenancy | Cross-workspace access with every credential kind | The isolation suites are the baseline the tester tries to beat |
| Uploads and parsing | Multipart and resumable uploads, URL import, the file manager, the parser host | Malicious documents, decompression and image bombs, parser exploits, content scanning with the clamd adapter |
| Outbound requests | URL import, HTTP nodes, tools, MCP client, outbound webhooks, model provider endpoints | SSRF against the metadata address, the platform's own services and the internal network |
| Agents | Prompt injection through documents, tool results and web pages; tool misuse; the code sandbox | Escape from the sandbox container; reaching another workspace's data through tools |
| Deployment | The Standard Compose profile and the Scale Kubernetes overlay as documented, with TLS at the proxy | Exposed ports, default credentials, container privileges, network policies |

Out of scope: the third-party services the deployment connects to (model providers, the scanning daemon, the object
store), volumetric denial of service, and physical or social attacks.

## The test tenant

1. **Environment.** A dedicated environment, never shared with real data: the Standard profile from the release
   candidate's images, behind the TLS proxy overlay, with the `observability` profile so that the tester's traffic can
   be traced. The scanning daemon of the `scanning.clamd` plugin runs beside it.
2. **Configuration.** As the [hardening guide](security-hardening.md) says for production: `ASPNETCORE_ENVIRONMENT=Production`,
   a key-encryption key, registration `InvitationOnly`, HSTS on, the CORS list empty, dynamic plugins off, the redaction
   hook on, content scanning fail-closed.
3. **Accounts.** A platform administrator kept by us; for the tester, two workspaces (A and B), each with an owner, an
   admin, an editor and a viewer; an API key of each scope in each workspace; an embed token of a published assistant
   in each. The tester is told the credentials of workspace A and the ids, but not the credentials, of workspace B.
4. **Data.** The reference corpus's synthetic documents (`tests/PrismRag.LoadTests` generates them), a model provider
   pointing at the simulated model of the load suite, so that no real provider is called, and one agent per node kind.
5. **Seeded flags.** A unique string in each workspace B resource (dataset name, document text, a secret of a tool
   credential, a memory): finding one from workspace A is a cross-tenant finding by definition.
6. **Monitoring.** We watch the audit log, the logs and the traces during the test, and keep them for the report.

## Rules of engagement

- Testing windows and source addresses are agreed in advance; the rate limits are left as configured.
- The tester may create, change and delete anything in workspace A and the platform settings they are given, and must
  not degrade the environment for longer than an hour.
- A finding of high or critical severity is reported to us the same day, not only in the final report.

## Severity and the gate

Findings are rated with CVSS 4.0 and mapped to critical, high, medium and low. Release E3 (general availability) needs
the test complete with no open high or critical finding (`release-check`, criterion E3-5); medium and low findings are
recorded in `implementation/STATUS.md` with an owner and a date.

## Fix and retest

1. **Triage** within two working days: confirm, rate, and record the finding as a row of the work package's record
   (`Open` with its severity), without the exploit's detail if it is not yet fixed.
2. **Fix** on a branch, with a test that fails before the fix: a case of the security suites (`PrismRag.Security.Tests`,
   tier `Security`), the web client's XSS set, or the sandbox escape set.
3. **Verify** with `./build.ps1 test-security` and the suites of the area, then deploy the fix to the test tenant.
4. **Retest** by the tester, who confirms the finding is closed; the retest is part of the contract.
5. **Close** the row with the commit and the retest's date; publish an advisory when a released version was affected
   (see the [security policy](../../../SECURITY.md)).

## Deliverables

- The tester's report: scope, method, findings with severity, evidence and reproduction, and the retest results.
- Our record: the findings' rows and their closure in `implementation/STATUS.md`, and the report kept with the release.

## Related

- [Threat-model review](../architecture/threat-model-review.md) · [Security hardening](security-hardening.md) · [Data-flow inventory](data-flow-inventory.md)
- Product document 06, [release criteria](../../../product/06-roadmap-and-release-criteria.md)
