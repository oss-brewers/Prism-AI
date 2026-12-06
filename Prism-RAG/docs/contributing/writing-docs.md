# Writing docs

**Level:** Beginner → Advanced · **Status:** Available now — the conventions below apply to every page under `Prism-RAG/docs/`; some paths are reserved for pages that later work packages write

## In short

This wiki is written for every reader, from someone who has never run Prism-RAG to someone extending its ports, so every page follows the same shape: a one-line level and status, a short summary, the fundamentals, the tasks, then exact reference. The most important rule is honesty about status: the product is early, and a page must never present something that is only designed as something that works. Everything a page states — keys, commands, defaults, error messages — comes from the code or the specifications, and links are relative so that they work in the repository and in any site built from it.

## Who reads this wiki

| Section | Reader |
|---|---|
| `getting-started/` | Someone new: what Prism-RAG is, its concepts, running it locally |
| `guide/` | People who use the product: workspaces, models, datasets, retrieval, chat, agents |
| `operate/` | Operators: configuration, deployment, database, monitoring, security, scaling, troubleshooting |
| `architecture/` | Engineers who want to know how it works inside |
| `extending/` | Plugin authors: ports, plugins, conformance kits |
| `contributing/` | People who change Prism-RAG itself |
| `Prism-AI/` | Evaluators and architects: Prism-RAG and Prism Flowline as one suite |
| `reference/` | The glossary and other look-up material |

## The shape of a page

1. **The title** as the only H1.
2. **One status line** directly under it:

   ```markdown
   **Level:** Beginner → Advanced · **Status:** Partly available — the API, the CLI and the admin console exist; quotas arrive with WP-9.3 (release R3)
   ```

3. **"In short"**: two to four plain sentences that a newcomer can read alone.
4. **Explanation from fundamentals up**: what the thing is and why, before how.
5. **Tasks**: how to do the common things, with commands that can be copied.
6. **Expert reference**: exact keys, defaults, options, error messages, in tables.
7. **"Related"**: other wiki pages and the specification sections behind the page.

Use GitHub-flavoured Markdown, tables for keys and targets, and Mermaid diagrams where a picture helps. Escape a `|` inside a table cell as `\|`, even inside code.

## Status values

| Value | Use when |
|---|---|
| `Available now` | Everything the page describes exists in code and is tested |
| `Partly available` | Some of it exists; say which part, and mark the rest in the body |
| `Designed — arrives with WP-x.y (release Rn)` | None of it exists yet |

To decide, check `implementation/STATUS.md` and the code itself. Inside a page, mark each designed item with the work package and release that bring it. Never present a missing build target as runnable: `./build.ps1` with no arguments marks them with `-`. Never describe a designed API, key or command as if it could be used.

## Accuracy

- **Never invent.** Every key, environment variable, command, option, default and error message comes from the code or the specifications. Quote error messages exactly as the code writes them, with run-time parts in angle brackets.
- When code and specification disagree, describe what the code does, mention what the design says, and tell the maintainers.
- Name the source file for anything an expert may want to check, with a relative link.

## Names

- **The reference implementation is never named.** The functional scope of Prism-RAG was derived by analysing an existing open-source platform. Documentation, like every other file in the repository, calls it "the reference implementation", and never writes its name, its vendor's name, or the brand names of its components. Before finishing a page, search it for those names, case-insensitively and with word boundaries.
- **No attribution to tools** that helped write a page: no generated-by lines in headers, footers or comments.
- **Normative names** are written exactly: `PrismRag.*` projects, `@prismrag/client`, `prismrag-web`, the `prismrag` CLI, `PrismRag:…` keys, `PRISMRAG_…` variables.
- **British English**: behaviour, organisation, licence (noun), analyse, catalogue.

## Links

Links are relative. From a page in `docs/<section>/`:

| Target | Link |
|---|---|
| Another page in the same section | `configuration.md` |
| A page in another section | `../guide/administration.md`, `../reference/glossary.md`, `../current-status.md` |
| A specification | `../../../design/07-api-security-operations.md`, `../../../implementation/STATUS.md`, `../../../product/README.md` |
| Code and build files | `../../src/Hosts/PrismRag.Api/ApiHost.cs`, `../../build/targets/verify.ps1`, `../../tests/build` |
| The CI workflow | `../../../.github/workflows/ci.yml` |

Link to a heading with an anchor only after checking that the heading exists; GitHub forms the anchor from the heading text in lower case, with spaces as hyphens and punctuation removed.

### Checking links

From the repository root, this prints every relative link under `Prism-RAG/docs` whose target does not exist, and nothing when all resolve:

```powershell
foreach ($f in Get-ChildItem Prism-RAG/docs -Recurse -Filter *.md) {
  foreach ($m in [regex]::Matches((Get-Content -Raw $f.FullName), '\]\((?!https?:|mailto:|#)([^)#\s]+)')) {
    if (-not (Test-Path (Join-Path $f.DirectoryName $m.Groups[1].Value))) { "$($f.FullName): $($m.Groups[1].Value)" }
  }
}
```

The same loop over `product`, `design`, `implementation` and the root Markdown files checks the specifications. On Linux, remember that paths are case-sensitive: a link that resolves on Windows may not.

## Reserved paths

These pages belong to later work packages, which write them as part of their deliverables. Do not create them early, and link to them only from a "designed" context.

| Path | Content | Written by |
|---|---|---|
| `docs/quickstart.md` | Journey J1 from `docker compose up` to the first cited answer | WP-4.12 (R1) |
| `docs/samples/` | Quick-start samples (≤ 30 lines) in .NET, TypeScript and Python: upload a document and ask a question; run by `QuickStartSampleTests` and `GeneratedClientSmokeTests` | WP-9.4 (R3) |
| `docs/deploy/*.md` | Per-profile guides, sizing, TLS, reverse proxy, upgrade | WP-9.7 (R3) |
| `docs/operate/telemetry.md` | Signals, attributes, content policy | WP-9.8 (R3) |

The generated reference of every configuration option (`OptionsDocumentationTests`) arrives with WP-9.12 (R3); until then the reference tables in [Operating: configuration](../operate/configuration.md) are kept by hand.

## When a change needs a docs change

Item 11 of the definition of done asks for the documentation of a feature and any operational procedure to be updated with the work package. In practice:

- a new or changed setting → the reference tables of [Operating: configuration](../operate/configuration.md);
- a new start-up failure → [Operating: troubleshooting](../operate/troubleshooting.md);
- a new build target → [Building and testing](building-and-testing.md);
- a feature moving from designed to available → its page's status line, and [Current status](../current-status.md).

## Related

- [Contributing](README.md) · [Specifications and work packages](specifications-and-work-packages.md)
- [Glossary](../reference/glossary.md) · [Current status](../current-status.md)
- [Phase 4, WP-4.12](../../../implementation/05-phase-4-retrieval-and-chat.md); [Phase 9, WP-9.4, WP-9.7 and WP-9.8](../../../implementation/10-phase-9-general-availability.md)
