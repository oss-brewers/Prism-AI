# The audit trail

Prism-Agents appends a record of every security-relevant action to an audit trail: each tool call and denied call, each approval and its
decision, guardrail verdicts, sandbox executions, retrievals, blocked outbound calls, changes of settings, policy and quotas, a tenant's
lifecycle, deletions, exports, reads across tenants and refused authorizations. The full list, with each outcome and kind of actor, is
[the audit actions](../reference/audit-actions.md).

This page explains what a record holds, how the chain makes tampering visible, how to read, verify and export it, and how old records are
removed. It also publishes the hash rule and the export format completely, so that an auditor can verify an export without Prism-Agents.

## What a record holds

| Field | Meaning |
|---|---|
| `sequence` | The record's place in its tenant's chain: 1, 2, 3 and so on, with no gap |
| `at` | When it happened |
| `actor_kind`, `actor_id` | Who: a `user`, an `agent`, a `service` or the `system`, and its identifier |
| `action` | What, such as `tool.call` or `settings.change` |
| `target_kind`, `target_id` | What it was done to: a tool, a run, a setting, a tenant |
| `outcome` | `succeeded`, `failed` or `denied` |
| `run_id`, `trace_id` | The run and the trace, when there is one, so a record leads to the run's timeline and its spans |
| `details` | Further facts, as strings: counts, names of changed settings, and the SHA-256 of content |
| `prev_hash`, `hash` | The chain (below) |

A record holds identifiers, counts and hashes, never content: not the text of a message, not a tool's arguments, not its result. Those are
named by their SHA-256 (such as `arguments_sha256` and `result_sha256`), which matches the hash the stores keep of the content before
redaction and encryption. A settings change names the fields that changed, never their values.

An action whose required record cannot be written fails (see [the fail-closed inventory](fail-closed-inventory.md)). The store refuses to update or delete a record; only the
owner's purge, below, removes old ones.

## One chain per tenant

Each tenant has its own chain. What belongs to no tenant — a call whose tenant could not be resolved, a read across tenants — is in the
chain of the reserved tenant `$system`. Each record carries the hash of the record before it, so changing, removing, inserting or moving a
record breaks the chain at that point, and verification names the first broken sequence.

## Reading and verifying

`IAuditReader` reads, exports and verifies a tenant's chain. Each member asks the host's authorizer for its permission in the tenant
(`audit.read`, `audit.export`, `audit.verify`), and verifying and exporting are themselves audited. The chain of `$system` is read through
the members of the system scope (`ReadSystemAsync`, `ExportSystemAsync`, `VerifySystemAsync`), which a host maps to an operator's interface
alone.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Security/Protection.cs#verify -->
```csharp
var audit = services.GetRequiredService<IAuditReader>();
var verification = await audit.VerifyAsync(auditor, tenant, AuditRange.All, ct);
if (!verification.Intact)
{
    Console.WriteLine($"The chain breaks at sequence {verification.FirstBrokenSequence}: {verification.Reason}");
}

// Export a range as a file that verifies by itself.
await using var file = File.Create($"audit-{tenant}.ndjson");
await audit.ExportAsync(auditor, tenant, new AuditRange { FromSequence = 1, ToSequence = 5_000 }, file, ct);
```

From the command line, with the application role's connection string:

```text
prism-agents audit verify --connection "<application connection string>" --tenant acme
prism-agents audit export --connection "<application connection string>" --tenant acme --from 1 --to 5000 --output acme-audit.ndjson
prism-agents audit verify --file acme-audit.ndjson
```

`audit verify` exits with 1 and names the first broken sequence when the chain does not verify. Run it on a schedule, and treat a failure
as an incident ([the runbook](../operations/runbook.md#the-audit-chain-does-not-verify)). See [the command-line tool](../operations/cli.md)
for every option.

## Purging old records

Audit records have their own retention, longer than that of runs. `prism-agents audit purge` removes the records older than the retention
by whole months, under the owner's connection (the only login that may delete an audit record), and leaves an anchor for each chain: the
sequence and hash of the last record it removed. The first record left links to the anchor, so the rest of the chain still verifies.

```text
prism-agents audit purge --connection "<owner connection string>" --retention-months 24
prism-agents audit purge --connection "<owner connection string>" --before 2025-01-01 --tenant acme
```

The default retention is 24 months. Export what your auditors need to keep before you purge it. Audit records are stored in monthly
partitions, which `prism-agents migrate` keeps 24 months ahead ([the database](../operations/database.md#partitions)).

## The hash rule

The hash of a record is the lower-case hexadecimal SHA-256 of the UTF-8 bytes of a text made of these thirteen values, joined by the
character U+001F (the unit separator), in this order, with no separator before the first or after the last:

1. `prev_hash`: the hash of the record before it in the same chain; the empty string for the chain's first record, or the anchor's hash
   after a purge
2. the tenant
3. `sequence`, in decimal digits, with no sign and no leading zero
4. the time, as the number of .NET ticks (units of 100 nanoseconds since 0001-01-01T00:00:00 UTC), in decimal digits; this is `at_ticks`
   in an export. The PostgreSQL store keeps the time to the microsecond, so its ticks end in a zero
5. `actor_kind`
6. `actor_id`
7. `action`
8. `target_kind`
9. `target_id`
10. `outcome`
11. `run_id`, or the empty string when the record has none
12. `trace_id`, or the empty string when the record has none
13. the details, as canonical JSON

**The canonical JSON of the details.** The details are a JSON object whose values are all strings. Its canonical text is `{`, then each
member as `"key":"value"` separated by `,`, then `}`, with no space or line break anywhere; members in the order of their keys compared by
UTF-16 code unit (ordinal order: `B` before `a`); each key and value escaped thus: `\` as `\\`; a line feed, carriage return, tab, backspace
and form feed as `\n`, `\r`, `\t`, `\b` and `\f`; every other character below U+0020 or above U+007E, and each of `"`, `&`, `'`, `+`, `<`,
`>` and `` ` ``, as `\u` followed by the four upper-case hexadecimal digits of its UTF-16 code unit (a character outside the basic plane is
two such escapes, one per surrogate). `/` is not escaped. An empty object is `{}`. For example, the details `{"b":"café <&>", "a":"1"}` are
`{"a":"1","b":"caf\u00E9 \u003C\u0026\u003E"}`. This is what .NET's `Utf8JsonWriter` writes with its default encoder.

## The export format

An export is a text file in UTF-8 with no byte-order mark. Each line is one JSON object ended by a line feed, the last line included: one
`anchor` line, one `record` line for each record of the range (oldest first), and one `end` line.

**The anchor line.**

| Member | Value |
|---|---|
| `kind` | `"anchor"` |
| `format` | `"prism-agents-audit"` |
| `version` | `1` |
| `tenant` | The tenant of every record of the export |
| `from_sequence`, `to_sequence` | The range asked for; `to_sequence` is `null` for a range to the end of the chain |
| `anchor_sequence` | The sequence before the first record: the first record's sequence must be this plus one |
| `anchor_hash` | The `prev_hash` the first record must have; the empty string when the first record is the chain's first |
| `hash_rule` | A reminder of the hash rule for a person reading the file; a verifier ignores it |
| `exported_at` | When the export was written, as ISO 8601 |

**A record line.** Every member is present, in this order, and none other: `kind` (`"record"`), `tenant`, `sequence` (a number), `id`,
`at` (ISO 8601 with seven decimal digits of the second and an offset of `+00:00`), `at_ticks` (a number), `actor_kind`, `actor_id`,
`action`, `target_kind`, `target_id`, `outcome`, `run_id` (a string or `null`), `trace_id` (a string or `null`), `details` (an object of
strings), `prev_hash`, `hash`. `id` is the record's identifier, which the hash does not cover.

**The end line.**

| Member | Value |
|---|---|
| `kind` | `"end"` |
| `records` | The number of record lines |
| `last_sequence` | The last record's sequence; `anchor_sequence` when there is no record |
| `last_hash` | The last record's hash; the empty string when there is no record |
| `digest` | The lower-case hexadecimal SHA-256 of every byte of the file before the end line, line feeds included |

## Verifying an export by hand

1. Read the first line. It must be an anchor line of format `prism-agents-audit` and version 1. Let *expected* be `anchor_sequence` plus
   one, and *previous* be `anchor_hash`.
2. For each following `record` line, in order: its `sequence` must be *expected* (otherwise a record is missing, inserted or moved, and
   *expected* is the first broken sequence); its `tenant` must be the anchor's; its `prev_hash` must be *previous*; `at` and `at_ticks` must
   name the same instant; its `hash` must be the hash computed by the rule above with *previous* as the previous hash. Then *previous*
   becomes its `hash`, and *expected* grows by one.
3. The line after the last record must be the end line, and the last line of the file. Its `records`, `last_sequence` and `last_hash` must
   match what was read, and its `digest` must be the SHA-256 of the bytes before it. A file without an end line was cut short.

The first failing check names the first broken sequence. A change outside what the hashes cover, such as `exported_at`, is found by the
digest. An export of a range verifies by itself, because its anchor line carries the link to the records before it; to check that link
against the chain, compare `anchor_hash` with the hash of the record at `anchor_sequence`, in an earlier export or in the database.
