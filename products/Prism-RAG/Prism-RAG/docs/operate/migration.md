# Importing from the reference implementation

**Level:** Intermediate → Advanced · **Status:** Not usable against the context layer today — the import tool `prismrag-migrate` (`tools/PrismRag.Migration`) plans an import from an export, but its `import` command still calls the platform's routes that left with the re-scope. Whether the tool is kept and reworked for the context layer, or retired, is a decision waiting for the owner (C6 phase-end record)

## In short

Prism-RAG has no wire compatibility with the reference implementation, the open-source platform whose functional scope
the original platform was derived from. A deployment of it was meant to move across by **import**: an operator exports
its database tables and its object storage to a folder, and the import tool reads that folder and creates the
equivalent resources through Prism-RAG's public API. Documents are not converted: their original files are uploaded and
ingested again by Prism-RAG's own templates.

The tool was built for the platform, which had users, team workspaces, model provider instances, chat assistants and
agents. The context layer has none of those: users and teams are the identity provider's and Prism AI Studio's, models
are Prism Gateway's, and assistants and agents are Prism AI Studio's and Prism-Agents'. What the context layer can take
from such an export is its **knowledge**:

| From the export | Into the context layer | Today |
|---|---|---|
| Knowledge bases | Datasets of the importing tenant, with their chunking settings mapped onto template pins | Planned by the tool; not imported, as the tool first makes a team workspace through a route that no longer exists, and every dataset waits on it |
| Documents | The original files, uploaded through the resumable upload and ingested | The same |
| Users, teams and memberships | Nothing: the identity provider's subjects and groups, and grants on the datasets | Left out |
| Model configuration | Nothing: a Prism Gateway connection the operator makes | Left out |
| Chat assistants and agents | Nothing: retrieval templates may stand in for an assistant's retrieval settings; the rest is Prism AI Studio's | Left out |

## What works: planning

`plan` needs no deployment. It reads the export and writes `prismrag-migration-report.md` (and `.json`) into the
export's folder: what an import would create, every element that has no equivalent, and what would be left to do.

```sh
dotnet publish tools/PrismRag.Migration -c Release
prismrag-migrate plan --export ./export
```

The export is a folder with a `manifest.json`, one text file per table under `tables/`, and the object storage under
`objects/`, one folder per bucket. Which tables and columns, the exact format, and how each value is mapped are in the
versioned mapping document, [`tools/PrismRag.Migration/MAPPING.md`](../../tools/PrismRag.Migration/MAPPING.md), the only
place that describes the source's formats. Leave the secret columns the mapping lists out of the export: the tool never
reads them.

The report still describes the platform's targets (workspaces, provider instances, assistants, agent drafts), as the
mapping does; read it for the knowledge bases and documents only.

## What does not work: importing

`prismrag-migrate import --export … --server …` runs its steps in order — users, workspaces and invitations, provider
instances and models, default models, datasets, documents, assistants, agents — against `/rag/v1`. Against a deployment
of the context layer the first steps are refused, because their routes are gone, and the datasets and documents are
reported as *blocked* by the failed workspace step. It exits with code 1 and imports nothing.

Until the owner decides, move knowledge across by hand: create the datasets (`POST /rag/v1/datasets`), pin the
templates that match the source's chunking (`PUT /rag/v1/datasets/{id}/templates`, see
[Templates and skills](../guide/templates-and-skills.md)), and upload the files from the export's `objects/` folder with
the clients ([APIs, SDKs and the CLI](../guide/apis-sdks-and-cli.md)).

## If the tool is kept

The rework the context layer would need, for the record of the owner's decision:

- Import into the tenant of the caller's credential (an API key that administers the tenant), with no workspace step.
- Map a knowledge base's parser and chunking settings to the template pins of C7.1's conversion (the built-in template of
  its mode, and a tenant template that extends it where the settings differ), not to the dataset's platform settings.
- Map an assistant's retrieval settings to a retrieval template, and report the rest as Prism AI Studio's.
- Drop the user, workspace, provider, default-model and agent steps, and the options file's credentials.
- Rewrite `MAPPING.md` for those targets, and this page with it.

## Reference

| Option | Command | Meaning |
|---|---|---|
| `--export <folder>` | both | The export's folder (required) |
| `--options <file>` | both | Provider ids and API keys by source provider (the platform's targets) |
| `--report <file>` | both | Where the report goes, as Markdown and as JSON beside it; `prismrag-migration-report.md` in the export's folder by default |
| `--ledger <file>` | both | The import ledger, which makes a second run skip what completed; `prismrag-migration-ledger.json` by default |
| `--server <address>` | `import` | The deployment's address |
| `--api-key-stdin` | `import` | Read an API key from standard input (`PRISM_RAG_API_KEY` in the environment works too) |

The tool talks to the deployment only through its public API, with the .NET client; it never writes to Prism-RAG's
database.

## Related

- [Datasets and documents](../guide/datasets-and-documents.md) · [Templates and skills](../guide/templates-and-skills.md)
- [The Prism AI suite](../Prism-AI/README.md) — where users, models, assistants and agents went
