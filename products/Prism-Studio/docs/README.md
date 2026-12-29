# Prism AI Studio documents

Prism AI Studio is where people design, try, publish and run AI solutions: agents, teams of agents, flows and context layers, served as chat pages, APIs, schedules, webhooks and channels. It runs on Prism Gateway (models), Prism AI Workflow (flows), Prism-Agents (agents) and, where a deployment has it, Prism-RAG (context layers).

Start with the guide written for what you do.

| You are | Read | It covers |
|---|---|---|
| A builder: you make solutions | [The builders' guide](builders/README.md) | A first agent, a team, a flow, a context layer, trying and evaluating, publishing and apps, a delivery pipeline, with the gallery's six templates as worked examples |
| A workspace administrator | [The administrators' guide](administrators/README.md) | Members and roles, groups and grants, policy, the catalogue, keys and embed tokens, quotas, retention, privacy and the audit trail |
| An operator: you run a deployment | [The operators' guide](operators/README.md) | The three profiles, roles and planes, configuration, health, telemetry and the dashboards, upgrade, backup and the deployment's policy |
| An extension author | [The extension authors' guide](extensions/README.md) | Node types, tool sources, guardrails, channels and templates, the conformance kit and the sample extension |
| Someone who ran Prism-RAG's pre-release with its canvas and agents | [Moving from Prism-RAG's pre-release](migrating-from-prism-rag.md) | What moved to Studio, where it is now, and what to do |

## Reference

[The reference](reference/README.md) is written from the product itself and checked against it: [the API](reference/api.md), [events of a run](reference/events.md), [error codes](reference/errors.md), [validation codes](reference/validation.md), [node types](reference/nodes.md), [plan schemas](reference/plan-schemas.md), [configuration](reference/configuration.md) and [telemetry](reference/telemetry.md).

## Records

- [Interim measures](interim-measures.md): what Studio does for now because a component does not do it yet, and the condition that ends each.
- [Changes from the moved code](changes-from-moved-code.md): every behaviour of the code that came from Prism-RAG that changed in Studio, with its reason.

## How these documents are checked

`./build.ps1 docs` (from `products/Prism-Studio`) checks them, and `./build.ps1 docs -Fix` writes their generated parts again. The tests in `tests/Prism.Studio.Docs.Tests` fail when a generated part is stale, when a link does not resolve, when a code sample is not part of a compiled source, does not parse, names a route the API does not have or a command the command line does not accept, and when an option, error code, validation code, node type or instrument exists and is not documented, or is documented and does not exist. The builders' delivery pipeline is run against the end-to-end host (`DocsSamplesTests`).
