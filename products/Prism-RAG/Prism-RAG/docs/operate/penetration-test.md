# Penetration test

**Level:** Advanced · **Status:** Planned — the scope, the test tenant and the fix-and-retest cycle are ready; the independent test itself has not been run

## In short

Before general availability an independent tester attacks a deployment of Prism-RAG built from the release candidate,
and no high or critical finding may stay open. This page is the brief for that test: what is in scope,
how the test tenant is set up, what the tester is given, and how findings are fixed and retested. The test cannot be run
from the repository: it needs an outside party, an environment of its own, and a contract.

## Scope

| Area | In scope | Notes |
|---|---|---|
| API host | Every route of `/rag/v1` (and the `/api/v1` alias of the reference host), the MCP server (`/mcp`), the external retrieval API, `/health/*`, `/openapi/v1.json`, `/scalar` | The description at `/openapi/v1.json` lists the routes; the authorization matrix (`AuthorizationMatrixTests`) lists what each requires |
| Authentication | Access tokens of the deployment's issuer (claims of tenant, subject, groups, permissions and roles; forged, expired and other-audience tokens), API keys (`prk_` and the older form), the first key of `--bootstrap` | |
| Tenancy | Cross-tenant access with every credential kind, through every route and every MCP tool | The isolation suites are the baseline the tester tries to beat |
| Document access | A document's access list on every path: retrieval, answers, the tools, the graph, compiled artifacts, memory, citations | `AccessOnEveryPathTests` is the baseline |
| Passage handles | Forged, expired, other-tenant and unreadable `ref`s given to `POST /rag/v1/citations:attribute` | |
| Uploads and parsing | Multipart and resumable uploads, URL import, skill uploads, the parser host | Malicious documents, decompression and image bombs, parser exploits, content scanning with the clamd adapter |
| Outbound requests | URL import, connectors, a tenant's own model connection, web search, outbound webhooks, remote parsers | SSRF against the metadata address, Prism-RAG's own services and the internal network |
| Models | Instructions hidden in documents, in extraction and in skill files; output that tries to break the answer check or the citation markers | No model obeys content: content reaches a model as reference material |
| Deployment | The Standard Compose profile and the Scale Kubernetes overlay as documented, with TLS at the proxy | Exposed ports, default credentials, container privileges, network policies |

Out of scope: the third-party services the deployment connects to (model providers, the identity provider, the scanning
daemon, the object store), Prism Gateway's own management API (tested with Prism Gateway), volumetric denial of service,
and physical or social attacks.

## The test tenant

1. **Environment.** A dedicated environment, never shared with real data: the Standard profile from the release
   candidate's images, behind the TLS proxy overlay, with the `observability` profile so that the tester's traffic can
   be traced. The scanning daemon of the `scanning.clamd` plugin runs beside it, and a test identity provider issues the
   tokens.
2. **Configuration.** As the [hardening guide](security-hardening.md) says for production: `ASPNETCORE_ENVIRONMENT=Production`,
   a key-encryption key, HSTS on, the CORS list empty, dynamic plugins off, the redaction hook on, content scanning
   fail-closed, `KnownTenantsOnly` on.
3. **Credentials.** A deployment administrator kept by us; for the tester, two tenants (A and B), each with tokens of an
   administrator, an editor and a reader, groups that documents' access lists name, and an API key of each role. The
   tester is told the credentials of tenant A and the identifiers, but not the credentials, of tenant B.
4. **Data.** The reference corpus's synthetic documents (`tests/PrismRag.LoadTests` generates them), restricted documents
   with access lists, a compiled graph, memories, and a Prism Gateway connection to the simulated model of the load
   suite, so that no real provider is called.
5. **Seeded flags.** A unique string in each tenant B resource (dataset name, document text, a connector credential, a
   memory, a skill file): finding one from tenant A is a cross-tenant finding by definition. The same in tenant A's
   restricted documents, for a caller outside their access lists.
6. **Monitoring.** We watch the audit records, the logs and the traces during the test, and keep them for the report.

## Rules of engagement

- Testing windows and source addresses are agreed in advance; the rate limits are left as configured.
- The tester may create, change and delete anything in tenant A and the deployment settings they are given, and must
  not degrade the environment for longer than an hour.
- A finding of high or critical severity is reported to us the same day, not only in the final report.

## Severity and the gate

Findings are rated with CVSS 4.0 and mapped to critical, high, medium and low. Release 1.0 needs the test complete with
no open high or critical finding; medium and low findings are recorded in the implementation plan's status with an owner
and a date.

## Fix and retest

1. **Triage** within two working days: confirm, rate, and record the finding as a row of the work package's record
   (`Open` with its severity), without the exploit's detail if it is not yet fixed.
2. **Fix** on a branch, with a test that fails before the fix: a case of the security suites (`PrismRag.Security.Tests`,
   tier `Security`) or of the isolation and access suites.
3. **Verify** with `./build.ps1 test-security` and the suites of the area, then deploy the fix to the test tenant.
4. **Retest** by the tester, who confirms the finding is closed; the retest is part of the contract.
5. **Close** the row with the commit and the retest's date; publish an advisory when a released version was affected
   (see the [security policy](../../../SECURITY.md)).

## Deliverables

- The tester's report: scope, method, findings with severity, evidence and reproduction, and the retest results.
- Our record: the findings' rows and their closure in the implementation plan's [status](../../../design/implementation/STATUS.md), and the report kept with the release.

## Related

- [Threat-model review](../architecture/threat-model-review.md) · [Security hardening](security-hardening.md) · [Data-flow inventory](data-flow-inventory.md)
- [System requirements](../../../design/product/requirements/system-requirements.md), section 12 (release criteria)
