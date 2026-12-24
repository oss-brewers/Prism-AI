# Prism-RAG — Product Specification

**Status:** Draft v1.0 · **Date:** 2026-11-23 · **Product name:** Prism-RAG

Prism-RAG is a self-hostable knowledge and agent platform for .NET organisations. It turns documents and connected data sources into a governed, searchable knowledge layer, and lets teams build grounded chat assistants, search experiences and multi-step AI agents on top of it. It is built on Microsoft Agent Framework for .NET and the `Microsoft.Extensions.AI` family, and every external dependency (models, vector/search store, database, storage, queue, parsers, connectors, channels, sandbox) is a swappable plugin.

This folder says **what** the product does and **how well** it must do it. The companion `design/` folder says **how** it is built, and the `implementation/` folder gives the low-level plan for building it and in what order.

## Documents

| # | Document | Contents |
|---|---|---|
| 01 | [Vision and scope](01-vision-and-scope.md) | Problem, vision, personas, goals and non-goals, product principles, success metrics, scope by release |
| 02 | [Functional requirements](02-functional-requirements.md) | Every capability as numbered, prioritised requirements with defaults, limits and acceptance criteria |
| 03 | [Non-functional requirements](03-non-functional-requirements.md) | Performance, scale, availability, security, privacy, observability, quality and portability targets |
| 04 | [User journeys and UX](04-user-journeys-and-ux.md) | End-to-end journeys, screen inventory, UX rules |
| 05 | [API and integration surface](05-api-and-integration-surface.md) | Resource model, streaming events, OpenAI-compatible API, MCP, webhooks, CLI, SDK |
| 06 | [Roadmap and release criteria](06-roadmap-and-release-criteria.md) | Release train, MVP definition, exit criteria, risks, open questions |
| — | [Glossary](glossary.md) | Product vocabulary |

## Conventions

**Requirement identifiers.** `FR-<AREA>-<nnn>` for functional and `NFR-<CATEGORY>-<nnn>` for non-functional requirements. Identifiers are stable: a retired requirement keeps its number and is marked *Withdrawn*.

**Priority.**

| Priority | Meaning | Release |
|---|---|---|
| **P0** | Required for the first usable product (MVP) | R1 |
| **P1** | Required for general availability | R2–R3 |
| **P2** | Planned fast-follow after GA | R4 |
| **P3** | Optional; built when a customer need is confirmed | Unscheduled |

**Normative language.** "Must" is a requirement, "should" is a strong default that needs a recorded reason to drop, "may" is permitted behaviour.

**Defaults.** Where a requirement gives a default value, the value is the out-of-the-box setting and must be configurable unless the text says "fixed".

**Reference implementation.** Functional scope was derived by analysing an existing open-source platform of the same category, used here only as a behavioural reference. This specification is self-contained: nothing in it depends on that platform's code, formats or APIs, except the optional migration toolkit in FR-MIG.

## Traceability

Each functional requirement is traced forward to the work package that delivers it and the tests that prove it in `implementation/12-traceability-matrix.md`. A requirement without a delivering work package and at least one automated acceptance test is not considered planned.
