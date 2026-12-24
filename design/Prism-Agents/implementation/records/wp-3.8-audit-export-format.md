# WP-3.8 — The audit chain and its export: the format

**Date:** 2026-12-24 · **Work package:** [WP-3.8](../04-phase-3-storage-tenancy-and-security.md) · **Design:** [09, section 8](../../design/09-tenancy-security-and-audit.md)

This record states the hash rule of the audit chain and the format of an export, completely enough to verify an export without Prism-Agents. `IndependentVerifierTests` (`products/Prism-Agents/tests/Prism.Agents.IntegrationTests`) holds a verifier written from this page alone: it shares no code with the writer, and references neither `AuditHash` nor `AuditExport`. Until the operator's guide exists (WP-8.10), this page is where the rule is published (design 09, section 8.2, "Published").

## 1. The chain

Each tenant has one chain. The records of an operation that belongs to no tenant are in the chain of the reserved tenant `$system`.

| Field | Meaning |
|---|---|
| `sequence` | The record's place in its tenant's chain: 1, 2, 3 and so on, with no gap |
| `prev_hash` | The `hash` of the record before it in the same chain; the empty string for the first record, or the anchor's hash after a purge |
| `hash` | The record's hash, by the rule of section 2 |

A purge removes the oldest records of a chain and leaves an anchor: the sequence and the hash of the last record it removed. The first record left has the sequence after the anchor's, and its `prev_hash` is the anchor's hash.

## 2. The hash rule

The hash of a record is the lower-case hexadecimal SHA-256 of the UTF-8 bytes of a text made of these thirteen values, joined by the character U+001F (the unit separator), in this order:

1. `prev_hash`
2. the tenant
3. `sequence`, in decimal digits, with no sign and no leading zero
4. the time, as the number of .NET ticks (units of 100 nanoseconds since 0001-01-01T00:00:00 UTC), in decimal digits; this is `at_ticks` of an export
5. `actor_kind`
6. `actor_id`
7. `action`
8. `target_kind`
9. `target_id`
10. `outcome`
11. `run_id`, or the empty string when the record has none
12. `trace_id`, or the empty string when the record has none
13. the details, as the canonical JSON of section 2.1

There is no separator before the first value or after the last. The stores compute the hash when they append a record; the PostgreSQL store computes it in SQL (`prism_agents.append_audit`), and keeps the time to the microsecond, so that its ticks end in a zero.

### 2.1 The canonical JSON of the details

The details are a JSON object whose values are all strings. Its canonical text is:

- `{`, then each member as `"key":"value"`, separated by `,`, then `}`; with no space or line break anywhere;
- the members in the order of their keys compared by UTF-16 code unit (ordinal order: `B` before `a`);
- each key and each value escaped thus: `\` as `\\`; a line feed, a carriage return, a tab, a backspace and a form feed as `\n`, `\r`, `\t`, `\b` and `\f`; and every other character below U+0020 or above U+007E, and each of `"`, `&`, `'`, `+`, `<`, `>` and `` ` ``, as `\u` followed by the four upper-case hexadecimal digits of its UTF-16 code unit (a character outside the basic plane is two such escapes, one per surrogate). `/` is not escaped.

An empty object is `{}`. For example, the details `{"b":"café <&>", "a":"1"}` are `{"a":"1","b":"caf\u00E9 \u003C\u0026\u003E"}`. This is what .NET's `Utf8JsonWriter` writes with its default encoder, and what Prism-RAG's evidence pack states for its own chain.

## 3. The export

An export is a text file in UTF-8 with no byte-order mark. Each line is one JSON object, ended by a line feed (U+000A), the last line included. Lines are in this order:

1. one line of kind `anchor`;
2. one line of kind `record` for each record of the range, oldest first;
3. one line of kind `end`.

### 3.1 The anchor line

| Member | Value |
|---|---|
| `kind` | `"anchor"` |
| `format` | `"prism-agents-audit"` |
| `version` | `1` |
| `tenant` | The tenant of every record of the export |
| `from_sequence`, `to_sequence` | The range asked for; `to_sequence` is `null` for a range to the end of the chain |
| `anchor_sequence` | The sequence before the first record of the export: the first record's sequence must be this plus one |
| `anchor_hash` | The `prev_hash` that the first record must have; the empty string when the first record is the chain's first |
| `hash_rule` | A reminder of section 2, for a person reading the file; a verifier ignores it |
| `exported_at` | When the export was written, as ISO 8601 |

### 3.2 A record line

Every member is present, in this order, and none other: `kind` (`"record"`), `tenant`, `sequence` (a number), `id`, `at` (the time as ISO 8601 with seven decimal digits of the second and an offset of `+00:00`), `at_ticks` (a number: the time in ticks, section 2), `actor_kind`, `actor_id`, `action`, `target_kind`, `target_id`, `outcome`, `run_id` (a string or `null`), `trace_id` (a string or `null`), `details` (an object of strings), `prev_hash`, `hash`. `id` is the record's identifier, which the hash does not cover. A record holds identifiers, counts and hashes, never the text of a message, a tool's arguments or its result (SEC-13): those are named in `details` by their SHA-256, such as `arguments_sha256` and `result_sha256`.

### 3.3 The end line

| Member | Value |
|---|---|
| `kind` | `"end"` |
| `records` | The number of record lines |
| `last_sequence` | The last record's sequence; `anchor_sequence` when there is no record |
| `last_hash` | The last record's hash; the empty string when there is no record |
| `digest` | The lower-case hexadecimal SHA-256 of every byte of the file before the end line, line feeds included |

## 4. Verifying an export

1. Read the first line. It must be an anchor line of format `prism-agents-audit` and version 1. Let *expected* be `anchor_sequence` plus one, and *previous* be `anchor_hash`.
2. For each following line of kind `record`, in order:
   - its `sequence` must be *expected*; otherwise a record is missing, was inserted or was moved, and *expected* is the first broken sequence;
   - its `tenant` must be the anchor's;
   - its `prev_hash` must be *previous*;
   - `at` and `at_ticks` must name the same instant;
   - its `hash` must be the hash of section 2, computed from its members with *previous* as the previous hash;
   - then *previous* becomes its `hash`, and *expected* grows by one.
3. The line after the last record must be the end line, and it must be the last line. Its `records`, `last_sequence` and `last_hash` must match what was read, and its `digest` must be the SHA-256 of the bytes before it. A file without an end line was cut short.

The first failing check names the first broken sequence. A change outside what the hashes cover, such as `exported_at`, is found by the digest, with no sequence. An export of a range verifies by itself: its anchor line carries the link to the records before it. To check that link against the chain, compare `anchor_hash` with the hash of the record at `anchor_sequence`, in an export of an earlier range or in the database.
