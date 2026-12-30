# Prism-Agents documentation

Prism-Agents is a .NET library for building agents that run safely in production: durable runs that survive a restart, tools behind
approvals and guardrails, tenants kept apart, a sandbox for code a model wrote, an audit trail, and every model call through Prism Gateway.
It runs inside your application as a library; a database and the optional server package make it a service.

> **Status: pre-release.** Prism-Agents is built and not released. The source carries version 1.0.0, which names the version being prepared;
> no package and no image of it is published yet. These pages describe 1.0 as built. Until the first release, the packages are built from
> this repository ([installation](getting-started/installation.md#before-the-first-release)).

New here? Read [the quick start](getting-started/quick-start.md), then [the concepts](getting-started/concepts.md).

## Getting started

| Page | What it covers |
|---|---|
| [Quick start](getting-started/quick-start.md) | A working agent with one tool, in fewer than 20 lines |
| [Installation](getting-started/installation.md) | The packages and what each is for |
| [Concepts](getting-started/concepts.md) | Agents, runs, steps, sessions, tools, approvals, run hosts and tenants, on one page |
| [The samples](../samples/README.md) | Programs that run as they are, one per area |

## Building agents

| Page | What it covers |
|---|---|
| [Defining agents](guides/defining-agents.md) | Agents in code and in configuration, versions, instructions, structured output, limits |
| [Models](guides/models.md) | Models through Prism Gateway: connections, fallbacks, capabilities, cost |
| [Tools](guides/tools.md) | Your functions as tools, risk classes, built-in tools, hosted tools, MCP servers |
| [Guardrails and hooks](guides/guardrails-and-hooks.md) | Checking input, tool calls and output; your code at each point of a run |
| [Context and memory](guides/context-and-memory.md) | What the model sees at each step, context providers and strategies, long-term memory |
| [Knowledge with Prism-RAG](guides/knowledge-with-prism-rag.md) | Retrieval as the user, sources and citations |
| [Code execution](guides/code-execution.md) | The code tool in a sandbox |
| [Files](guides/files.md) | Files in and out of runs, limits and media types |

## Running agents

| Page | What it covers |
|---|---|
| [Run hosts](guides/run-hosts.md) | The in-process host and the durable Prism AI Workflow host, events and streaming, roles |
| [Sessions](guides/sessions.md) | Conversations that span runs |
| [Approvals and questions](guides/approvals-and-questions.md) | Waiting for a person's decision or answer, rules, expiry, the queue |
| [Multi-agent work](guides/multi-agent.md) | Delegation, handoff and workflows of agents, under one budget |
| [Agents in other processes (A2A preview)](guides/a2a-preview.md) | Serving and calling agents over the Agent-to-Agent protocol |
| [Testing and evaluation](guides/testing-and-evaluation.md) | The testing package, record and replay, the evaluation harness |

## Tenancy and security

| Page | What it covers |
|---|---|
| [The security model](security/README.md) | How the pieces fit: tenants, permissions, policies, the sandbox, the outbound guard, the audit trail |
| [Tenants](security/tenancy.md) | Single and multi-tenant hosts, tenant administration, settings and quotas, the deployment's ceilings |
| [Permissions](reference/permissions.md) | Every permission and the operation that demands it |
| [Secrets and content protection](security/secrets-and-content-protection.md) | Secret providers, redaction, encryption and re-keying |
| [The audit trail](security/audit-trail.md) | What is recorded, the hash chain, verification, export and purge |
| [Retention, deletion and export](security/retention-and-deletion.md) | Retention periods, deleting runs, sessions, users and tenants, the tenant export |
| [What fails closed](security/fail-closed-inventory.md) | Every check that refuses when it cannot decide |
| [Sandbox isolation levels](security/sandbox-isolation-levels.md) | What each level stops, and what it cannot |
| [Reporting a vulnerability](../SECURITY.md) | The security policy |

## Operations

| Page | What it covers |
|---|---|
| [Changes in 1.0 that need your action](operations/release-notes-actions.md) | Settings to make before or after upgrading to 1.0 |
| [Deployment](operations/deployment.md) | Deployment shapes, roles of processes, the composition a host and the tool share |
| [The database](operations/database.md) | PostgreSQL, its roles, TLS, migrations and partitions |
| [Configuration reference](operations/configuration.md) | Every setting, generated from the code |
| [Health checks](operations/health.md) | Liveness and readiness |
| [Telemetry reference](operations/telemetry.md) | Spans, attributes, events and metrics |
| [Runbook](operations/runbook.md) | What to do when an alert fires |
| [Sandbox setup](operations/sandbox-setup.md) | The container provider, the executor service, images |
| [Upgrade and rollback](operations/upgrade.md) | A rolling upgrade with no run lost |
| [Backup and restore](operations/backup-and-restore.md) | One database, one backup |
| [The command-line tool](operations/cli.md) | Every command of `prism-agents` |
| [The HTTP interface](operations/http-api.md) | The server package's routes |
| [The operator console](operations/operator-console.md) | Approvals, questions, runs and tenants in a browser |
| [SOC 2 mapping](operations/soc2-mapping.md) | What Prism-Agents provides for each criterion, and what is yours |
| [Releasing Prism-Agents](operations/release.md) | How a release is built and published |

## Reference

| Page | What it covers |
|---|---|
| [Error codes and troubleshooting](reference/error-codes.md) | Every error code, what it means and what to do |
| [Permissions](reference/permissions.md) | The permissions and the authorisation matrix |
| [Audit actions](reference/audit-actions.md) | Every action, outcome and kind of actor of an audit record |
| [Configuration](operations/configuration.md), [telemetry](operations/telemetry.md), [command line](operations/cli.md), [HTTP](operations/http-api.md) | Generated from the code |
| [OpenAPI document](reference/server-openapi.json) | The server package's routes, with their shapes |
| [The remote sandbox protocol](sandbox-protocol.md) | The protocol between the remote provider and the executor |
| The API | Every public type and member has its documentation comment, which your IDE shows from the packages |

## Extending Prism-Agents

| Page | What it covers |
|---|---|
| [Extension points](extending/README.md) | Each interface you can replace, how to register it, and an example |
| [The conformance kits](extending/conformance.md) | Test suites that prove an implementation of an extension point behaves |
| [The conformance and platform matrix](conformance/matrix.md) | Every implementation and platform the release is tested on |
