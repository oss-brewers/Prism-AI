# Compliance evidence pack

**Level:** Intermediate → Advanced · **Status:** Being rebuilt for the context layer. The target `./build.ps1 evidence-pack` collects what exists and lists in the pack's index what it cannot show: the audit sample left with the platform's accounts and audit log, no test writes the deletion check's reports yet, and the checks of the controls mapping and the data-flow inventory are still skipped (2026-12-30): work package C7.6 was to restore them, and that part is open

## In short

The compliance evidence pack is a folder of files that shows, for one commit of Prism-RAG, what the product does for
security and privacy and the proof of it: a mapping of the product's controls to ISO/IEC 27001:2022, the SOC 2 trust
services criteria and the GDPR, the result of every test the mapping links, the data-flow inventory, the deletion
check's reports, the security test reports and the scans.

Give it to whoever assesses a deployment: an auditor, a data-protection officer, a customer's security team. It does not
certify anything. It shows the product's part of controls whose other parts are the operator's: policies, people,
premises, suppliers, incident handling and the configuration of the deployment itself. In a deployment of the Prism AI
suite, the parts that other components own (accounts and sign-in, the audit store, model credentials and usage) are
evidenced by those components.

## What the pack holds

The pack is written to `artifacts/evidence-pack/<first 12 characters of the commit>/`:

| Part | Files | What it shows | State |
|---|---|---|---|
| Index | `README.md` | The commit, when the pack was built, the totals of the tests, what the pack does not show, and what failed | Kept |
| Controls | `controls/controls-mapping.md`, `controls/results.md`, `controls/linked-tests.json` | The [controls mapping](controls-mapping.md), and for each control the result of each test it links on this commit | The mapping is rewritten for the context layer; its link checks (`EvidencePackBuildTests`) are skipped until C7.6 |
| Data flows | `data-flow/data-flow-inventory.md`, `data-flow/data-flow-inventory.json`, `data-flow/egress-observed.json` | Every store and destination by data category, generated from the code (the [data-flow inventory](../operate/data-flow-inventory.md)), and the names and addresses a running API host reached during a journey through its public surfaces | Kept |
| Audit | `audit/audit-sample.jsonl`, `audit/audit-verification.json` | The platform's audit log after a scripted scenario, with its hash chain verified | **Gone**: the scenario (`ComplianceScenarioTests`) signed users in, invited members and asked an assistant, and the hash-chained log was the platform's. Prism-RAG now writes audit records to the host's sink (`IKnowledgeAuditSink`); in the suite's host that is Prism-Agents' audit store, whose own evidence covers the chain. The builder no longer expects these files, and the pack's index says why |
| Retention and deletion | `retention/deletion-reports.json` | The deletion check before and after a deletion | To be rewritten for a document, a dataset, an end user's memory and a tenant (`GET /rag/v1/admin/deletion-check`); until a test writes them, the pack's index lists the part as not shown |
| Security | `test-results/`, `security/scan.txt`, `security/scan-history.txt`, `security/sbom/`, `security/penetration-test-status.md`, `security/penetration-test-brief.md`, `security/threat-model-review.md` | The reports of the isolation, authorisation, access-list, SSRF, upload, injection and redaction tests; the dependency, licence and secret scans; the state of the penetration test; the [threat-model review](../architecture/threat-model-review.md) | Kept |
| Manifest | `manifest.json` | Every file with its size and SHA-256, and the commit | Kept |

## Building the pack

The pack is built from a commit: the target refuses to start when a tracked file differs from it.

```powershell
git status                    # nothing to commit
./build.ps1 evidence-pack     # Debug; add -Configuration Release for a release
```

It needs what the component and security tiers need (Docker, for PostgreSQL in containers), the network the scans use
(the NuGet and npm advisory databases), and Docker for `scan-history`. The target:

1. builds the solution;
2. runs `EvidencePackBuildTests` and `DataFlowInventoryTests`, which check the links of the controls mapping, generate
   the data-flow inventory and write the list of linked tests, and `EgressInventoryTests`, which records what a journey
   reaches;
3. runs the linked tests of every project, with `PRISM_RAG_EVIDENCE_DIR` set so that the tests that write files of the
   pack write them into it, and keeps each project's TRX report;
4. writes `controls/results.md` from the reports;
5. runs `scan` and `scan-history`, and copies the images' bills of materials when `./build.ps1 images` made them;
6. adds the penetration test's state and brief and the threat-model review;
7. writes the index and the manifest.

It fails, keeping the pack with the failures in its index, when a link is broken, a test it runs fails or a linked test
has no result, a test that writes a file of the pack ran and the file is missing, or a scan fails. A file whose writing
test was skipped, and the parts no test writes (the audit sample, the deletion reports), are listed in the index under
*Not shown by this pack*, and do not fail it.

Linked tests of tiers that need deployed images or a dedicated environment (`RestoreDrillTests`, `UpgradeTests` and
`ImageTests`) are not run by the pack. `controls/results.md` names the target that runs each; attach that gate's reports
from the release pipeline.

### The penetration test

No independent penetration test of Prism-RAG has been performed, and the pack says so in
`security/penetration-test-status.md`. When a test has been made, set `PRISM_RAG_PENTEST_REPORT` to its report's path
before building the pack: the report is copied into `security/` and the status changes. The brief for the test is
[Penetration test](../operate/penetration-test.md).

## Keeping it true

- The [controls mapping](controls-mapping.md) is read by `EvidencePackBuildTests` (`PrismRag.Deployment.Tests`, unit
  tier): its framework identifiers must exist in the frameworks, its requirements in the product's requirements, its
  tests in the compiled test assemblies, its documents on disk. These checks are skipped since the platform's documents
  were retired on 2026-12-26; restoring them against the context layer's requirements was planned for C7.6 and is
  still open. Add a row when the product gains a control; change a row when the tests that prove it move.
- The [data-flow inventory](../operate/data-flow-inventory.md) is generated by `DataFlowInventoryTests`: a new port,
  plugin or setting that names an endpoint fails the test until it is placed.
- The pack is not one of the release criteria of version 1.0 that `./build.ps1 release-check` checks; build it on the
  release commit for whoever assesses a deployment.

## Related

- [Controls mapping](controls-mapping.md) · [Data-flow inventory](../operate/data-flow-inventory.md) · [Security hardening](../operate/security-hardening.md) · [Penetration test](../operate/penetration-test.md) · [Threat-model review](../architecture/threat-model-review.md) · [Backup and restore](../operate/backup-and-restore.md)
