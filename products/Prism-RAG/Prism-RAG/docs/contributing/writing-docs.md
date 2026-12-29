# Writing docs

**Level:** Beginner → Advanced · **Status:** Available now — the conventions below apply to every page under `products/Prism-RAG/Prism-RAG/docs`

## In short

These guides are written for every reader, from someone who has never run Prism-RAG to someone extending its ports, so every page follows the same shape: a one-line level and status, a short summary, the fundamentals, the tasks, then exact reference. The most important rule is honesty: a page never presents something that is only designed as something that works, and never describes as Prism-RAG's what another component of the suite owns. Everything a page states — keys, commands, defaults, error messages — comes from the code or the design set, and links are relative so that they work in the repository and in the site `./build.ps1 docs-build` renders.

## Who reads these guides

| Section | Reader |
|---|---|
| `quickstart.md`, `getting-started/` | Someone new: what Prism-RAG is, its concepts, a first answer from it as a backend, running it from source |
| `guide/` | People who use the product: datasets, templates and skills, retrieval and strategies, answers, memory, sources, access, clients, embedding it in a host |
| `operate/`, `deploy/` | Operators: configuration, deployment, database, monitoring, security, scaling, troubleshooting |
| `architecture/` | Engineers who want to know how it works inside |
| `extending/` | Plugin authors and host authors: ports, plugins, conformance kits, host interfaces |
| `contributing/` | People who change Prism-RAG itself |
| `Prism-AI/` | Evaluators and architects: Prism-RAG as the context layer of the five components of the suite |
| `reference/` | The API reference, the configuration options, the glossary and other look-up material |

## The shape of a page

1. **The title** as the only H1.
2. **One status line** directly under it:

   ```markdown
   **Level:** Intermediate · **Status:** Available now — the strategies hybrid, corrective and graph; agentic needs a host's retriever
   ```

3. **"In short"**: two to four plain sentences that a newcomer can read alone.
4. **Explanation from fundamentals up**: what the thing is and why, before how.
5. **Tasks**: how to do the common things, with commands that can be copied.
6. **Expert reference**: exact keys, defaults, options, error messages, in tables.
7. **"Related"**: other pages and the design sections behind the page.

Use GitHub-flavoured Markdown and tables for keys and targets. A figure is a Mermaid source (`images/<name>.mmd`) beside its rendered SVG, which the page shows; `tools/prism-design-diagrams.py` at the root of the monorepo renders it and `--check` finds a stale one. Edit the `.mmd`, never the SVG. Escape a `|` inside a table cell as `\|`, even inside code.

## Status values

| Value | Use when |
|---|---|
| `Available now` | Everything the page describes exists in code and is tested |
| `Partly available` | Some of it exists; say which part, and mark the rest in the body |
| `Designed — arrives with C<p>.<n>` | None of it exists yet |

To decide, check [`STATUS.md`](../../../design/implementation/STATUS.md) and the code itself. Say so where a feature needs something from outside, such as a host's agentic retriever or Docker for a test tier. Never present a missing build target as runnable: `./build.ps1` with no arguments marks them with `-`.

## Accuracy

- **Never invent.** Every key, environment variable, command, option, default and error message comes from the code or the design set. Quote error messages exactly as the code writes them, with run-time parts in angle brackets.
- When code and design disagree, describe what the code does, mention what the design says, and tell the maintainers.
- Name the source file for anything an expert may want to check, with a relative link.

## Names

- **The reference implementation is never named.** The functional scope of the platform Prism-RAG was carved from was derived by analysing an existing open-source platform. Documentation, like every other file in the repository, calls it "the reference implementation", and never writes its name, its vendor's name, or the brand names of its components. Before finishing a page, search it for those names, case-insensitively and with word boundaries.
- **What left is not Prism-RAG's.** Assistants, agents, chat and conversations, channels, users and workspaces with their invitations and sign-in, model provider instances, the canvas, workflows and the sandbox belong to Prism AI Studio, Prism-Agents, Prism Gateway or Prism Workflow now. A page that mentions one says which component owns it.
- **No attribution to tools** that helped write a page: no generated-by lines in headers, footers or comments.
- **Normative names** are written exactly: `PrismRag.*` projects, `PrismAI.RAG.*` packages, `@prismrag/client`, the `prism-rag` tool, `Prism:Rag:…` keys, `PRISM_RAG_…` variables, routes under `/rag/v1`.
- **British English**: behaviour, organisation, licence (noun), analyse, catalogue.

## Links

Links are relative. From a page in `docs/<section>/`:

| Target | Link |
|---|---|
| Another page in the same section | `configuration.md` |
| A page in another section | `../guide/administration.md`, `../reference/glossary.md` |
| The design set | `../../../design/low-level-design/L10-api-contracts.md`, `../../../design/implementation/STATUS.md` |
| Code and build files | `../../src/Server/PrismRag.Server/PrismRagServer.cs`, `../../build/targets/verify.ps1`, `../../tests/build` |
| Another component's documentation | `../../../../Prism-Gateway/docs/index.md` |
| The suite's design | `../../../../../design/architecture/prism-suite-architecture.md` |

Link to a heading with an anchor only after checking that the heading exists; GitHub forms the anchor from the heading text in lower case, with spaces as hyphens and punctuation removed. The platform's removed documents are not linked: name them as `docs/design/06-retrieval-and-rag.md` of the platform, at the tag `prism-rag-platform-fixed-point`.

### Checking links

`./build.ps1 docs-build` renders every page and fails on a relative link that resolves to nothing. Without it, from `products/Prism-RAG/Prism-RAG` this prints every broken relative link under `docs`, and nothing when all resolve:

```powershell
foreach ($f in Get-ChildItem docs -Recurse -Filter *.md) {
  foreach ($m in [regex]::Matches((Get-Content -Raw $f.FullName), '\]\((?!https?:|mailto:|#)([^)#\s]+)')) {
    if (-not (Test-Path (Join-Path $f.DirectoryName $m.Groups[1].Value))) { "$($f.FullName): $($m.Groups[1].Value)" }
  }
}
```

On Linux paths are case-sensitive: a link that resolves on Windows may not.

## Generated pages

| Page | Generated from | Kept by |
|---|---|---|
| [`reference/options.md`](../reference/options.md) | The options classes | `OptionsDocumentationTests` in `PrismRag.Deployment.Tests` fails when the page and the classes differ; never edit it by hand |
| [`reference/api.md`](../reference/api.md) | `openapi/v1.json` and the MCP tools of the server package | Its generator; regenerate it after `openapi-check -Update` |
| [`operate/data-flow-inventory.md`](../operate/data-flow-inventory.md), its tables | `DataFlowInventory.cs` in `PrismRag.Deployment.Tests` | `DataFlowInventoryTests`, which fails when they differ; run it with `PRISM_RAG_UPDATE_DOCS=1` to write them |

The quick-start samples under `docs/samples` are run by `QuickStartSampleTests` (end-to-end tier) and `GeneratedClientSmokeTests` (release tier): a change to a client's helpers is checked against them.

## When a change needs a docs change

The definition of done asks for the documentation of a feature and any operational procedure to be updated with the work package. In practice:

- a new or changed setting → the options class's documentation (the generated options page follows) and, where operators need more, [Operating: configuration](../operate/configuration.md);
- a new or changed route or MCP tool → the description, then [the API reference](../reference/api.md), and the guide page of the feature;
- a new start-up failure → [Operating: troubleshooting](../operate/troubleshooting.md);
- a new build target → [Building and testing](building-and-testing.md).

## Related

- [Contributing](README.md) · [Specifications and work packages](specifications-and-work-packages.md)
- [Glossary](../reference/glossary.md)
