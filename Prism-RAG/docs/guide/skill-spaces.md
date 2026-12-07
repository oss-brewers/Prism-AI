# Skill spaces

**Level:** Beginner → Intermediate · **Status:** Available (WP-10.6, release R5)

## In short

A **skill** is a reusable package of instructions, with the reference files and scripts that go with it, that an agent loads only when its task needs it. A **skill space** is a folder of the file manager that holds skills. Attach a skill space to an Agent node and the model is told the name and description of each of its skills; when a request calls for one, the model loads its instructions, reads its files, or runs its scripts in the code sandbox (FR-TOOL-030).

## What a skill looks like

A skill is a folder with a `SKILL.md` in it. The file starts with front matter between two `---` lines, then the instructions in Markdown:

```markdown
---
name: pdf-forms
description: Fills PDF forms. Use it when the user gives a form to fill.
license: Apache-2.0
---
# Filling a PDF form

1. Read `reference.md` for the field names.
2. Run `scripts/fill.py` with the form and the values.
```

| Field | Required | Rules |
|---|---|---|
| `name` | Yes | Lower-case letters, digits and hyphens, as the skill format of the Agent Framework requires; unique in the space |
| `description` | Yes | What the skill does and when to use it: this is all the model sees until it loads the skill |
| `license`, `compatibility` | No | Shown with the skill |

Every other file in the skill's folder, and in folders below it that have no `SKILL.md` of their own, belongs to the skill:

| File | What the agent can do with it |
|---|---|
| A text resource (`.md`, `.txt`, `.json`, `.yaml`, `.yml`, `.csv`, `.tsv`, `.xml`, `.html`, `.sql`, `.ini`, `.toml`), at most 1 MiB | Read it |
| A script (`.py` for Python, `.js` or `.mjs` for JavaScript), at most 1 MiB | Run it in the code sandbox the administrator selected, with the arguments the model gives as named inputs |

A `SKILL.md` may be at most 256 KiB, and a space holds at most 500 skills.

## Making a skill space

1. Upload the folder of skills to the file manager (**Files**): uploading a folder keeps its tree. Python and JavaScript files are accepted as text; a file that starts with `#!` is refused, as every executable is.
2. Open **Skills**, give the space a name and choose the folder, then **Make the space**. The space is indexed at once.
3. The table shows how many skills the space holds and how many files its indexing could not take; select the space to see its skills and the reasons. After changing files in the folder, choose **Index again**.

Through the API: `POST /api/v1/skill-spaces` with `{ "name": "…", "folderId": "…" }`, `POST /api/v1/skill-spaces/{id}:reindex`, `GET /api/v1/skill-spaces/{id}/skills`, `GET /api/v1/skill-spaces/{id}/skills/{name}` (with the instructions), `PATCH` and `DELETE /api/v1/skill-spaces/{id}`. Any member reads and searches; an editor makes, changes, indexes and deletes. Deleting a space leaves its folder in the file manager.

## Searching skills

**Skills** has a search box; the API's is `GET /api/v1/skills/search?q=…`, with `spaceId` (repeatable) to keep to some spaces and `top` (1 to 50, 10 by default). Skills are ranked by how many words of the query their names hold (most), then their descriptions and folders; the whole name scores highest.

## Giving an agent skills

In the agent's canvas, open an **Agent** node and tick its **Skill spaces**. The checklist reports a space that is not in the workspace. When the agent runs:

- The model is told the name and description of every skill of the spaces, and gets three tools: `load_skill`, `read_skill_resource` and `run_skill_script`.
- Nothing of a skill is read until the model calls for it. Loading a skill or reading a resource needs no approval.
- Running a script needs the approval of a person, as any tool that runs code may, and runs only in the code sandbox the administrator selected ([Tools, MCP and sandbox](tools-mcp-and-sandbox.md)). Without a sandbox, or with one that does not run the script's language, the script does not run and the model is told why.
- When two spaces have a skill of the same name, the first space ticked wins.

## Related

- [Agents and workflows](agents-and-workflows.md) — the Agent node.
- [Datasets and documents](datasets-and-documents.md) — the file manager.
- [Protocol adapters](../extending/protocol-adapters.md) — other ways to run published agents.
