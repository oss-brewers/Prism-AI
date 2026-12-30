# Change log

Every release of Prism AI Studio, newest first. The form follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[Semantic Versioning](https://semver.org/spec/v2.0.0.html): within version 1, the public API of each package (`PublicAPI.Shipped.txt`) and the HTTP
API (`openapi/v1.0.0.json`) only grow, and the build fails on a breaking change to either.

## [1.0.0] — not yet released

The first release, which is being prepared: nothing of Prism AI Studio is released yet. The sources carry this version, and the repository has the
tag `v1.0.0`, set for the whole suite on 2026-12-29; both name the version being prepared, and neither is a release. `./build.ps1 release-check`
still reports gaps: [the release record](../../design/Prism-Studio/implementation/records/release-1.0.md) lists each release criterion with its
evidence and what each still waits for.

### Added

- **Workspaces and identity.** Accounts with passwords, a second factor, passkeys (with or without an address) and external identity providers;
  workspaces with members, invitations, roles, directory groups and grants on a resource; API keys and embed tokens; a single-workspace mode for
  one machine, with a one-time bootstrap link for the first operator; the workspace's deletion across every component; the workspace's export as
  a package.
- **Policy.** A workspace's policy within the deployment's bounds: models, tools, hosts, risk, limits and quotas, previewed against the live apps
  before it is saved.
- **Design.** Solutions with agents, teams, flows and context layers drawn on a canvas; drafts saved with history and merged across devices;
  validation in seven passes with a message and a fix for every finding, the same in the client and the server; publication of a design into
  immutable artefacts in one transaction, with versions, releases and a live version per app.
- **The catalogue.** Model connections and routes, tools (HTTP, OpenAPI imports, the web, email, SQL and scholarly search), MCP servers, skills,
  prompts with versions and drafting, guardrails and sandbox profiles, each judged by the workspace's policy.
- **The runtime pack.** Published agents run on Prism-Agents and flows on Prism AI Workflow, their models through Prism Gateway; the node pack of
  flows (switches, loops, iteration, subflows, waits, delays, approvals, questions, effects through a ledger that never repeats a recorded one).
- **Context layers** on Prism-RAG: the context catalogue and canvas, the compiler and importer, publication and activation, knowledge and memory on
  an agent with citations. Everything works without a context layer, and a deployment without one loads nothing of Prism-RAG.
- **Apps.** Chat (with attachments, Markdown and inline approvals), an embedded chat, an API, webhooks, schedules and messaging channels; runs that
  stream and resume anywhere; an OpenAI-compatible endpoint for an app.
- **Operate.** Runs with their trace and an overlay on the canvas, one inbox for every approval and question, usage and cost, audit with
  verification and export, health, evaluation sets and gates, retention and privacy requests.
- **The web client**, built new in React and TypeScript: the shell, sign-in, home and the gallery, the canvas editor for the four kinds, apps and
  chat, the inbox and runs, the catalogue, settings and policy, the operator's views and the context area; keyboard journeys and axe over every
  screen; in British English, with every text in a catalogue for further languages.
- **Packages and tools.** Sixteen packages `PrismAI.Studio.*`, among them a typed .NET client generated from the API's description, the plane
  fakes for tests (`PrismAI.Studio.Testing`) and the conformance kit for extensions (`PrismAI.Studio.Extensions.Testing`); the command line
  `prism-studio` for a delivery pipeline (validate, publish, evaluate, release, set live, migrate); solution packages that move between workspaces
  and deployments; a flow exported as a Prism AI Workflow document where that format expresses it.
- **The gallery** of six templates: an agent with tools, a team under a supervisor, and, with a context layer, a question-answering assistant over
  documents, a GraphRAG research assistant, a corrective RAG assistant and a document-extraction context layer.
- **Deployment.** The images `prism-studio` and `prism-studio-migrator`, built reproducibly, running as a user without privileges on a read-only
  file system; the profiles Minimal (Compose, with an overlay for a context layer), Standard (Compose, two instances of each part behind a load
  balancer) and Scale (Kustomize); `prism-studio migrate --all` for every component's schema and Studio's; upgrade and rollback by script;
  the parts run apart, with the components reached in process or over HTTP, and a runtime apart from Studio's schema reading published artefacts
  from the design part and a run's identity and passages from the apps part.
- **Documents**: guides for builders, workspace administrators, operators and extension authors, and a reference generated from the product.
- **The release's own checks**: `./build.ps1 release-check`, the public-API baselines, the frozen HTTP API, the software bill of materials
  (`./build.ps1 sbom`), the signing step (`./build.ps1 sign`), and one baseline of the schema for a new database.

### Changed

- From the code that left Prism-RAG (its canvas, node pack and the Agents, Conversations and Channels modules): every behaviour that changed is in
  [the record of changes from the moved code](docs/changes-from-moved-code.md), and [notes for Prism-RAG's pre-release users](docs/migrating-from-prism-rag.md)
  say what to do with a workspace of it.

### Known limits

- Built on Prism Gateway, Prism AI Workflow and Prism-Agents from local feeds, each at 1.0.0 and not released; the release takes their releases.
- The interim measures Studio takes until a component changes, each with the condition that ends it: [docs/interim-measures.md](docs/interim-measures.md).
