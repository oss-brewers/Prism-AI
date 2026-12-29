# The builders' guide

For people who make solutions in Prism AI Studio: agents, teams, flows and context layers, tried, evaluated, published and served as apps. You need the role *builder* (or higher) in a workspace. The gallery's six templates are the worked examples; each section says which one to open.

## Contents

- [The ideas in one page](#the-ideas-in-one-page)
- [A first agent](#a-first-agent)
- [A team](#a-team)
- [A flow](#a-flow)
- [A context layer](#a-context-layer)
- [Trying and evaluating](#trying-and-evaluating)
- [Publishing and apps](#publishing-and-apps)
- [A delivery pipeline](#a-delivery-pipeline)
- [When something is refused](#when-something-is-refused)

## The ideas in one page

| Term | What it is |
|---|---|
| Workspace | Where a team works: its members, its catalogue, its policy, its solutions and its apps. Nothing crosses from one workspace to another |
| Solution | A folder of designs that belong together, such as a help desk's agent, its team and its context layer |
| Design | One thing you draw on a canvas. Its kind is fixed when you make it: **agent**, **team**, **flow** or **context** |
| Draft | The design as you are editing it. It is saved as you work, against the version it was based on, so two people cannot overwrite each other unseen |
| Version | A draft published: checked, compiled into a plan with every reference pinned, and never changed afterwards |
| App | How people and programs reach a version: a chat page, an API, a schedule, a webhook, a channel on a messaging platform, or a search page. An app serves its *live* version, which you choose |
| Catalogue | What designs use and the workspace keeps once: model routes, tools and their credentials, MCP servers, skills, prompts, guardrail choices, sandbox profiles and context bindings |

A design is checked by the validator as you draw. Each finding has a code, a message that says what is wrong and a fix that says what to do; [the validation codes](../reference/validation.md) lists them all. A finding of severity error stops a publication.

## A first agent

**Template: Agent with tools** (`agent-with-tools`). An assistant that answers by itself and fetches a public web page when a question needs one. It needs a model connection and nothing else.

1. Open **Solutions**, choose **New from the gallery** and pick *Agent with tools*. The short form asks which model route the agent uses; the workspace's default is offered.
2. The solution opens on its one design, *Assistant*. The canvas of an agent has the agent in the middle and its attachments around it: here a tool, `fetch`.
3. Select the agent to edit its instructions and its model. Select the tool to see what it may reach.
4. Choose **Try**: the draft is published as a test and run as you, in a panel beside the canvas. Each step lights up as it runs.

The same from a program, with a workspace's API key:

```http
POST /api/v1/workspaces/acme/solutions:from-template
Content-Type: application/json

{ "template": "agent-with-tools", "name": "Web helper" }
```

What an agent can be given, each an attachment of the canvas ([the node types of an agent design](../reference/nodes.md#agent-designs)):

| Attachment | Gives the agent |
|---|---|
| Tool | A function it may call: one of the catalogue's tools, with its credential and risk |
| MCP server | The tools an MCP server offers, once an administrator has accepted its list |
| Knowledge | Retrieval from a context layer: its passages, cited in the answer |
| Memory | What a context layer remembers between conversations |
| Skill | Instructions and files it loads when a task needs them; a skill that runs scripts needs a sandbox |
| Guardrail | A check of what goes in and comes out: it lets through, changes, blocks or asks a person |
| Sandbox | Somewhere to run code, within the workspace's sandbox profile |
| Delegate, handoff | Another agent design to ask, or to hand the conversation to |

An agent's limits (tokens, time, tool calls) stay within the workspace's ceiling; CNV-605 says when they do not.

## A team

**Template: Team under a supervisor** (`supervised-team`). A supervisor that hands each part of a request to a researcher or a writer and puts their answers together.

A team design names agent designs as its members and a pattern for how they work together. The template has four designs: *Supervisor*, *Researcher* and *Writer* (each an agent) and *Team*, whose canvas holds the lead and its two members. The lead decides who works next; the members answer to it.

- To change what a member does, open its own agent design: the team uses the member's published version, or its draft when you try the team.
- To add a member, draw a member node on the team's canvas and choose an agent design of the solution. CNV-220 and CNV-221 say when the members do not fit the pattern or cannot be reached.
- Publish the members and the team together as one release (see [Publishing and apps](#publishing-and-apps)); CNV-509 says when a member has no published version and is not in the release.

## A flow

A flow is a series of steps with branches, loops, waits and people in it: a request that needs an approval, a document that goes through several agents, a task that runs every night. No template is a flow; start from **New design**, kind *flow*.

Every flow begins at **Start** (`begin`), which receives the question, the files and who asked. From there, draw steps and connect them:

| To | Use |
|---|---|
| Ask a model or an agent | `model`, `agent`, `team` |
| Branch | `switch` (by rules), `categorize` (by a model's judgement) |
| Repeat | `loop`, `iteration` (each item of a list), `parallel` |
| Ask a person | `await-response` (a question), `approval` (yes or no, with assignees and an expiry) |
| Wait | `delay`, `wait-event`, `subflow` |
| Retrieve from a context layer | `retrieval`, `answer`, `memory-read`, `memory-write` |
| Work with data | `text`, `variable-assigner`, `variable-aggregator`, `data-operations`, `list-operations`, `document-generator`, `code` |
| Reach other systems | `tool`, `http-request` |
| Reply | `message` |

A step reads what earlier steps gave as `{{nodeId.value}}`: `{{begin.query}}` is the question. The validator checks each reference: CNV-401 when the step it names never runs first, CNV-402 when it may be empty on some path, CNV-406 when it is on another branch of a parallel step. [The node types of a flow](../reference/nodes.md#flow-designs) lists each step's settings and the values it writes.

A flow that asks a person waits for as long as it must: the run is parked, the question goes to the person's inbox, and the run goes on when they answer, whether that is a minute or a week later. A flow served by an API app should not ask a person (CNV-511): a program calling it cannot answer.

A flow can be written as a Prism AI Workflow document where it uses only what that format expresses:

```shell
prism-studio flow export support/triage --format prism-workflow
```

When it cannot, the command names each node that prevents it and why.

## A context layer

A context layer turns documents into something agents and flows can search: parsed, cut into passages, enriched, embedded and indexed by Prism-RAG, and searched by a strategy you choose. It needs a deployment with the context plane and a workspace with a context binding; without them the four templates below are not offered.

Its canvas has two lanes. **Ingestion**: a dataset, the routes documents take by their type or path, and the stages along each route (parse, chunk, enrich, extract, compile, embed, index, in that order, each once; parse, chunk and index are needed: CNV-231). **Retrieval**: the strategy that searches, and the answer's settings.

| Template | What it shows |
|---|---|
| *Question-answering assistant over documents* (`document-qa`) | The usual layer: documents parsed, cut into passages, embedded, and searched by meaning and by words; an agent answers from them with citations |
| *GraphRAG research assistant* (`graphrag-research`) | A `compile` stage builds a graph of the entities and relations in the passages; the agent answers research questions across it |
| *Corrective RAG assistant* (`corrective-rag`) | A strategy that grades each passage it retrieves, rewrites the question and searches again when they do not suffice |
| *Document-extraction context layer* (`document-extraction`) | An `extract` stage writes each document's title, parties, dates and a summary into its metadata as it arrives |

To create one of them, map the template's binding to yours:

```http
POST /api/v1/workspaces/acme/solutions:from-template
Content-Type: application/json

{ "template": "document-qa", "name": "Policies", "mapping": { "bindings": { "main": "docs" } } }
```

Before publishing, try the draft: **Sample** runs one document through the ingestion lane and shows each stage's result, and **Try retrieval** asks a question through the retrieval lane and shows the passages found. Pass 7 of the validator asks the bound Prism-RAG what it accepts: CNV-701 to CNV-703 carry its answer.

Publishing a context layer gives Prism-RAG its templates; activating it re-ingests what must be ingested again. Agents attach the layer as *knowledge* or *memory*, flows read it with `retrieval`.

## Trying and evaluating

**Try** runs the draft as you, with every step's input and output shown on the canvas. A try is a run like any other, marked as a test: it is in the run list, it costs what it costs, and it can wait for an approval that you decide yourself.

An **evaluation set** is a list of cases, each an input and what the run must satisfy: its output equals a text, contains phrases, matches a pattern or fits a schema; it called (or did not call) certain tools, in an order; it cited sources; it ended with a status; and it stayed within a cost, a number of steps and a number of tokens. Run a set against the draft or a version; the result lists each case as passed or failed, with why, the cost and the duration. **Compare** puts two runs of a set side by side, a case that passed and now fails first.

```http
POST /api/v1/workspaces/acme/evaluation-sets
Content-Type: application/json

{ "name": "Helper checks", "design": "support/helper" }
```

```http
POST /api/v1/workspaces/acme/evaluation-sets/helper-checks/cases
Content-Type: application/json

{ "id": "present", "input": "Are you there?", "expect": { "output": { "contains": ["answering"] } } }
```

An app can require a set to pass before a version goes live: that is a *gate*, and `studio.app.gate_failed` says when a version did not pass.

## Publishing and apps

**Publish** checks the draft (passes 1 to 6, and 7 for a context layer), resolves every reference to the catalogue and to other designs, compiles the plan and stores it as the design's next version, all or nothing. A **release** publishes several designs of a solution together, in the order they name each other: a team with its members, an agent with the delegate it calls.

```shell
prism-studio design validate support/helper
prism-studio design publish support/helper --notes "Shorter answers."
prism-studio release create support --design helper --design triage --notes "Together."
```

An **app** serves a design. Make it once, then choose which version is live; changing the live version, or going back to an earlier one, is one step and is recorded.

| Kind | Serves | Reached by |
|---|---|---|
| `chat` | An agent, a team or a conversational flow | A page in Studio, or embedded in a site with an embed token |
| `api` | Any design | HTTP with a key: `POST /api/v1/workspaces/{workspace}/apps/{app}/runs`, and an OpenAI-compatible endpoint under `/openai/v1` |
| `schedule` | A flow, or an agent in task mode | Cron fields in a time zone |
| `webhook` | A flow or an agent | A call from another system to its address, checked by its signature |
| `channel` | An agent or a conversational flow | Slack, Teams, Telegram, Discord or WhatsApp |
| `search` | A context layer | A search page |

```http
POST /api/v1/workspaces/acme/apps
Content-Type: application/json

{ "slug": "help", "name": "Help", "kind": "api", "design": "support/helper" }
```

```http
PUT /api/v1/workspaces/acme/apps/help/live
Content-Type: application/json

{ "version": 1, "reason": "First release." }
```

A run of an API app answers with its event stream, or with the finished run when you ask it to wait:

```http
POST /api/v1/workspaces/acme/apps/help/runs
Content-Type: application/json

{ "input": { "text": "Are you there?" }, "wait": "PT60S" }
```

The stream's events (a step started, a token of the answer, a tool called, an approval asked, the run completed) are listed in [events of a run](../reference/events.md). A stream that breaks is resumed from its last event with `Last-Event-ID`, and nothing is lost: the run goes on without you.

A chat page keeps each person's conversations, with their files and their ratings of answers. When a run asks a person something, it waits in the inbox of whoever it is assigned to; the conversation goes on when they answer.

## A delivery pipeline

The command line `prism-studio` does from a pipeline what you do in the browser. It reads the deployment, the workspace and the key from `PRISM_STUDIO_SERVER`, `PRISM_STUDIO_WORKSPACE` and `PRISM_STUDIO_KEY`, writes JSON with `-o json`, and ends with an exit code a pipeline can act on: 0 done, 1 refused or unreachable, 2 a wrong command line, 3 not signed in, 4 the content did not pass (a design with errors, an evaluation that failed).

This is the pipeline for the design `support/helper`, its evaluation set `helper-checks` and its app `help`; the end-to-end tests run exactly these lines against a live host:

<!-- e2e: pipeline -->
```shell
prism-studio design validate support/helper -o json
prism-studio release create support --design helper --notes "From the pipeline." -o json
prism-studio eval run helper-checks --version 1 --wait --timeout 120 -o json
prism-studio app set-live help --version 1 --reason "Released by the pipeline." -o json
```

A solution moves between workspaces and deployments as a file. The package holds the designs' drafts and the catalogue items they use, never a secret's value; importing maps what it needs (a model target, a credential's name, a binding: `model.<target>=<target>`, `credential.<name>=<name>`, `binding.<slug>=<slug>`) to what the target has, and refuses with the list when something is missing (`studio.import.unmapped`).

```shell
prism-studio solution export support --file support.zip
prism-studio solution import support.zip --solution support-copy --map model.route:support=route:chat --map credential.orders-api=orders-api
```

## When something is refused

Every refusal says what happened and what to do next. In the browser the message and its next step are on the screen; over the API the problem document carries a stable `code`, a `title` and a `detail` for a person, and a `traceId` to quote. [The error codes](../reference/errors.md) gives each code's meaning and next step. The ones a builder meets most:

| Code | What to do |
|---|---|
| [`studio.design.draft_changed`](../reference/errors.md#studio.design.draft_changed) | Someone else saved: load the current draft, review, then save on top of it |
| [`studio.design.locked`](../reference/errors.md#studio.design.locked) | Someone else is editing: wait, or take the lock over |
| [`studio.design.invalid`](../reference/errors.md#studio.design.invalid) | Fix each finding listed, by its code |
| [`studio.publish.unresolved`](../reference/errors.md#studio.publish.unresolved) | A reference names something missing or unpublished: fix or publish it |
| [`studio.catalogue.outside_policy`](../reference/errors.md#studio.catalogue.outside_policy) | The workspace's policy does not allow it: choose another, or ask an administrator |
| [`studio.plane.unavailable`](../reference/errors.md#studio.plane.unavailable) | A component did not answer: try again shortly; nothing was lost |
