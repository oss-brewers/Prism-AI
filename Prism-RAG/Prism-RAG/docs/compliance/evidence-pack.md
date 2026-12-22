# Compliance evidence pack

**Level:** Intermediate → Advanced · **Status:** Available now — `./build.ps1 evidence-pack` assembles the pack from a commit; the independent penetration test is not performed, and the pack says so

## In short

The compliance evidence pack is a folder of files that shows, for one commit of Prism-RAG, what the product does for
security and privacy and the proof of it: a mapping of the product's controls to ISO/IEC 27001:2022, the SOC 2 trust
services criteria and the GDPR, the result of every test the mapping links, the data-flow inventory, a sample of the
audit trail with its hash chain verified, the deletion check's reports, the security test reports and the scans. It is
the third exit criterion of release R5 (E5-3).

Give it to whoever assesses a deployment: an auditor, a data-protection officer, a customer's security team. It does not
certify anything. It shows the product's part of controls whose other parts are the operator's: policies, people,
premises, suppliers, incident handling and the configuration of the deployment itself.

## What is in the pack

The pack is written to `artifacts/evidence-pack/<first 12 characters of the commit>/`:

| Part | Files | What it shows |
|---|---|---|
| Index | `README.md` | The commit, when the pack was built, the totals of the tests, what the pack does not show, and what failed |
| Controls | `controls/controls-mapping.md`, `controls/results.md`, `controls/linked-tests.json` | The [controls mapping](controls-mapping.md), and for each control the result of each test it links on this commit |
| Data flows | `data-flow/data-flow-inventory.md`, `data-flow/data-flow-inventory.json`, `data-flow/egress-observed.json` | Every store and destination by data category, generated from the code (the [data-flow inventory](../operate/data-flow-inventory.md)), and the names and addresses a running API host reached during a journey through its public surfaces |
| Audit | `audit/audit-sample.jsonl`, `audit/audit-verification.json` | The whole audit log after the scripted compliance scenario, as the administrators' export gives it, and the verification of its hash chain by the platform and by an independent verifier |
| Retention and deletion | `retention/deletion-reports.json` | The administration's deletion check (NFR-PRIV-003) for a document and a workspace, before and after their deletion |
| Security | `test-results/`, `security/scan.txt`, `security/scan-history.txt`, `security/sbom/` (when the images were built), `security/penetration-test-status.md`, `security/penetration-test-brief.md`, `security/threat-model-review.md` | The reports of the isolation, authorisation, SSRF, upload, sandbox, injection, redaction and audit tests; the dependency, licence and secret scans; the state of the penetration test; the threat-model review |
| Manifest | `manifest.json` | Every file with its size and SHA-256, and the commit |

### The scripted compliance scenario

`ComplianceScenarioTests` (`PrismRag.Platform.Tests`) runs one scenario through the whole API host and its workers, on
PostgreSQL in a container, and writes the audit and deletion files of the pack:

1. An administrator, an owner and a member register. A sign-in with a wrong passphrase is refused; the owner signs in.
2. The owner makes a team, invites the member as a viewer and makes them an editor, creates an API key and revokes it.
3. The owner adds a model provider, a dataset and a document, which the workers index, and asks an assistant a question.
4. The owner sets the conversations' retention to 30 days, exports the workspace and downloads the export.
5. The owner deletes the document; the deletion check runs before and after. The owner removes the member and deletes
   the workspace; the deletion check runs before and after the deletion job.
6. The administrator exports the whole audit log and verifies its chain.

The test requires each step's audit record, in order, with its actor, workspace, target and outcome; no secret (the API
key, the passphrase) in the export; an intact chain by the platform's verification and by an independent verifier of
the export; a broken chain at the right record when one record of a copy is changed; and nothing left of the document
or the workspace.

### Verifying the audit sample yourself

Each line of `audit/audit-sample.jsonl` is one record, oldest first. A record's `hash` is the SHA-256, written as
lower-case hexadecimal, of the UTF-8 text that joins with the unit separator (U+001F), in this order:

1. the previous record's `hash` (empty for the first record of the log);
2. `sequence`, as a decimal number;
3. `at`, as the number of 100-nanosecond ticks since 0001-01-01T00:00:00Z (the .NET `UtcTicks`);
4. `workspace` and `actor` as the bare GUID in its 36-character form, or empty;
5. `action`, `outcome`, `targetKind`, `targetId` and `sourceAddress`, each empty when absent;
6. `details` as a JSON object of strings with its keys sorted ordinally, with no white space, and with the characters
   outside ASCII and the HTML-sensitive ones (`<`, `>`, `&`, `'`, `"`, `+`) written as `\uXXXX`, as .NET's default JSON
   encoder writes them (`{}` when there are none).

A changed, removed or inserted record breaks the chain at that record and every one after it. The export holds the
whole log only when it is taken without a filter, as the pack's is. The platform checks the same chain at
`GET /api/v1/admin/audit/verify`.

## Building the pack

The pack is built from a commit: the target refuses to start when a tracked file differs from it.

```powershell
git status                    # nothing to commit
./build.ps1 evidence-pack     # Debug; add -Configuration Release for a release
```

It needs what the Integration and Security tiers need (Docker, for PostgreSQL in containers), the network the scans use
(the NuGet and npm advisory databases), and Docker for `scan-history`. It takes about as long as the security tier and
the linked integration tests together.

The target:

1. builds the solution;
2. runs `EvidencePackBuildTests` and `DataFlowInventoryTests`, which check every link of the controls mapping against
   the compiled test assemblies, generate the data-flow inventory and write the list of linked tests;
3. runs the linked tests of every project, with `PRISMRAG_EVIDENCE_DIR` set so that the scenario and the egress test
   write their files into the pack, and keeps each project's TRX report;
4. writes `controls/results.md` from the reports;
5. runs `scan` and `scan-history`, and copies the images' bills of materials when `./build.ps1 images` made them;
6. adds the penetration test's state and brief and the threat-model review;
7. writes the index and the manifest.

It fails, keeping the pack with the failures in its index, when a link is broken, a linked test fails or has no result,
a file the tests write is missing, or a scan fails.

Linked tests of tiers that need deployed images, a browser or a dedicated environment (`RestoreDrillTests`,
`UpgradeTests` and `ImageTests` of the release and end-to-end tiers) are not run by the pack. `controls/results.md` names
the target that runs each; attach that gate's reports from the release pipeline.

### The penetration test

No independent penetration test of Prism-RAG has been performed. NFR-SEC-017 and the exit criterion E3-5 stay open, and
the pack says so in `security/penetration-test-status.md`. When a test has been made, set `PRISMRAG_PENTEST_REPORT` to
its report's path before building the pack: the report is copied into `security/` and the status changes. The brief for
the test is [Penetration test](../operate/penetration-test.md).

## Keeping it true

- The [controls mapping](controls-mapping.md) is checked by `EvidencePackBuildTests` (`PrismRag.Deployment.Tests`, unit
  tier): its framework identifiers exist in the frameworks, its requirements in the product specification, its tests in
  the compiled test assemblies, its documents on disk. Add a row when the product gains a control; change a row when the
  tests that prove it move.
- The [data-flow inventory](../operate/data-flow-inventory.md) is generated by `DataFlowInventoryTests`: a new port,
  plugin or setting that names an endpoint fails the test until it is placed.
- The files the pack's tests write and the builder's list of them are compared by `EvidencePackBuildTests`.
- `./build.ps1 release-check` lists E5-3 with these tests, and asks the release manager to attest that the pack was
  assembled on the release commit.

## Related

- [Controls mapping](controls-mapping.md) · [Data-flow inventory](../operate/data-flow-inventory.md) · [Security hardening](../operate/security-hardening.md) · [Penetration test](../operate/penetration-test.md) · [Threat-model review](../architecture/threat-model-review.md) · [Backup and restore](../operate/backup-and-restore.md)
