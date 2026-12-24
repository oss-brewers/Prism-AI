# Migrating a deployment of the reference implementation

**Level:** Intermediate → Advanced · **Status:** Available — the migration toolkit `prismrag-migrate` (WP-10.5, release R5, awaiting review)

## In short

Prism-RAG has no wire compatibility with the reference implementation, the open-source platform whose functional scope it was derived from (ADR-026). A deployment of it moves across by **import**: an operator exports its database tables and its object storage to a folder, and the migration toolkit reads that folder and creates the equivalent Prism-RAG resources through the public API, as a platform administrator. Documents are not converted: their original files are uploaded and ingested again by Prism-RAG's own pipelines.

| What is imported | Becomes |
|---|---|
| Users | Users, each with a random password nobody knows: they set their own with *Forgot your password?*, or sign in with single sign-on |
| Teams and their members | Team workspaces, owned by the importing administrator, with each member invited in a mapped role |
| Model configuration | Provider instances and models, and the workspaces' default models. **No secrets**: API keys are given at import time or entered afterwards |
| Datasets | Datasets with the same template and their settings mapped |
| Documents | The original files, uploaded and queued for ingestion |
| Chat assistants | Assistants with their prompts, model settings and retrieval settings |
| Agents | Agent drafts, converted node by node on a best-effort basis |

Everything that cannot be carried over is listed in the **migration report**, element by element. The import is **repeatable**: a ledger records what each run created, keyed by the source's ids, so running it again creates nothing new and a run that failed part-way carries on where it stopped (FR-MIG-001…003).

## Before you start

- A Prism-RAG deployment of release R5 or later, with the model-provider plugins the source used, the parsers and chunkers for the source's file types, and a platform administrator account (or an API key of one).
- The source platform stopped or read-only, so that the export is consistent.
- Disk space for the export: the database tables are small; the object storage is the size of every uploaded file.
- The toolkit, `prismrag-migrate`, built from `tools/PrismRag.Migration` (`dotnet publish tools/PrismRag.Migration -c Release`).

## Step 1: export the source

The export is a folder with a `manifest.json`, one text file per table under `tables/`, and the object storage under `objects/`, one folder per bucket. The tables are written with the source database's own command-line client in batch mode, and the buckets copied with any S3 client. Which tables and columns, the exact format, and how each value is mapped are in the versioned mapping document, [`tools/PrismRag.Migration/MAPPING.md`](../../tools/PrismRag.Migration/MAPPING.md), which is the only place that describes the source's formats.

Leave the secret columns the mapping lists out of the export. The toolkit never reads them, but an export without them is safer to copy around.

## Step 2: plan

```sh
prismrag-migrate plan --export ./export
```

`plan` needs no deployment. It reads the export and writes `prismrag-migration-report.md` (and `.json`) into the export's folder: what the import would create, every element that has no equivalent, and what will be left to do. Read it before importing; the usual findings are a model provider the mapping does not know, and settings of the source with no Prism-RAG equivalent.

## Step 3: give the import its options (optional)

An options file maps source providers the mapping does not know to Prism-RAG providers, and gives the API keys of the provider instances, which the export never holds:

```json
{
  "providers": { "SomeProvider": "openai-compatible" },
  "credentials": { "OpenAI": "<key>" }
}
```

The keys go to the deployment's secret store with their instances and are written nowhere else: not in the ledger, not in the report. Keep the file out of version control and delete it after the import.

## Step 4: import

```sh
# As a platform administrator, with the password on standard input
printf '%s' "$ADMIN_PASSWORD" | prismrag-migrate import --export ./export --server https://rag.example.com \
  --email admin@example.com --password-stdin --options ./options.json

# Or with an API key of a platform administrator
printf '%s' "$PRISMRAG_KEY" | prismrag-migrate import --export ./export --server https://rag.example.com --api-key-stdin
```

`PRISMRAG_API_KEY` in the environment works too when neither `--api-key-stdin` nor `--email` is given.

The import runs its steps in order: users, workspaces and invitations, provider instances and models, default models, datasets, documents, assistants, agents. Each document is uploaded with the resumable upload and queued for ingestion at once; ingestion runs on the deployment's workers afterwards, and you follow it on each dataset's page.

| Exit code | Meaning |
|---|---|
| 0 | Every step completed |
| 1 | Some steps failed or were blocked by a failed step; the report says which and why |
| 2 | The command line, the export or the ledger is wrong |
| 3 | The account could not sign in, or is not a platform administrator |

## Step 5: when a step fails, fix and run again

A step that fails does not stop the import: it is reported, and the steps that need it are reported as *blocked*. A typical example is a team whose datasets name no embedding model the deployment has, while the workspace has no default embedding model either. Fix the cause (here, give the workspace a provider instance and a default embedding model) and run the same command again. The ledger, `prismrag-migration-ledger.json` beside the export by default (`--ledger` names another file), makes the second run skip everything that completed and do only what is left.

Running the import again after the source changed updates what can be updated (users, workspaces, provider instances, default models, dataset settings, assistants and agent drafts) and leaves the rest, with a warning. To import a resource again from scratch, delete it in Prism-RAG and remove its entry from the ledger.

## Step 6: after the import

The report's *To do after the import* section lists what is left for a person:

- **Passwords.** Tell the users to set a password with *Forgot your password?* on the sign-in page, or to sign in with single sign-on.
- **Invitations.** Each member of a source team is invited to the workspace. With email configured, the invitations are sent; without it, the report holds each invitation's link, to pass on privately.
- **Ownership.** The importing administrator owns every imported workspace. Once a team's original owner has accepted their invitation, transfer the workspace to them (`POST /api/v1/workspaces/{id}/transfer`), then leave it if you should not stay a member.
- **Credentials.** Enter the API key of every provider instance that the options did not give a key for (the *Model providers* page), and the credentials of the agents' tools.
- **Sharing.** Imported datasets are shared with their workspace, because the administrator owns them. A dataset that only its creator saw in the source is flagged; make it private after the transfer if it should be.
- **Agents.** Each agent is imported as a draft. Open it, work through the canvas checklist, rebuild what the report lists as unmapped (nodes, tools, MCP servers, settings), and publish it.

## Reference

| Option | Command | Meaning |
|---|---|---|
| `--export <folder>` | both | The export's folder (required) |
| `--options <file>` | both | Provider ids and API keys by source provider |
| `--report <file>` | both | Where the report goes, as Markdown and as JSON beside it; `prismrag-migration-report.md` in the export's folder by default |
| `--ledger <file>` | both | The import ledger; `prismrag-migration-ledger.json` in the export's folder by default. `plan` reads it, if it exists, to show what is unchanged |
| `--server <address>` | `import` | The deployment's address (required) |
| `--api-key-stdin` | `import` | Read an API key of a platform administrator from standard input |
| `--email <address>` and `--password-stdin` | `import` | Sign in as a platform administrator, with the password from standard input |

The toolkit talks to the deployment only through its public API, with the .NET client library; it never writes to Prism-RAG's database. Its design is in the work package's record, [WP-10.5](../../../implementation/11-phase-10-enterprise-hardening.md#wp-105--migration-toolkit), and in [ADR-026](../../../design/09-architecture-decision-records.md#adr-026--no-wire-compatibility-with-the-reference-implementation).
