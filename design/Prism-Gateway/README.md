# Prism Gateway

| | |
|---|---|
| Status | Built on .NET 11, with version `1.0.0` in the source (`1.0.0-alpha.1` until 2026-12-29); not released. Requirements draft 0.1; 62 work packages, of which 45 are done, 13 in review, 2 in progress and 2 not started ([status](implementation/STATUS.md)) |
| Date | 2026-12-30 |

Prism Gateway is the model access layer of the Prism AI suite. Every product of the suite, Prism-Agents, Prism AI Workflow, Prism-RAG and Prism AI Studio, reaches its models through it. It is a set of .NET libraries on `Microsoft.Extensions.AI` (packages `PrismAI.Gateway.*`, configuration `Prism:Gateway:`, schema `prism_gateway`), with a reference host that serves an OpenAI-compatible API and management routes.

It gives a caller a model by name for a tenant, and takes care of the rest: the catalogue of models and connections, provider adapters, routing and fallback, retries and limits, usage, cost and quotas per tenant, secrets, telemetry, and recording and replay for tests. A product asks for a chat client and gets one that is governed; it never holds a provider key.

| Document | Read it for |
|---|---|
| [System requirements](product/requirements/system-requirements.md) | What the component does, for whom, and how well, with the `GW-` requirement ids |
| [Architecture](architecture/prism-gateway-architecture.md) | The system view: packages, the call pipeline, deployment, trust and seams |
| [Design](design/README.md) | What it is made of and why, in eleven documents: contracts, the call pipeline, providers and catalogue, usage and quotas, data, tenancy and security, hosting and operations, extraction and adoption, decision records, tests, traceability |
| [Implementation plan](implementation/README.md) | How it is built: 62 work packages in eight phases (0 to 7); the [status](implementation/STATUS.md) of each, with every deviation from the plan |
| [Traceability matrix](implementation/09-traceability-matrix.md) | Which work packages and tests prove each requirement |

The code is in [`products/Prism-Gateway`](../../products/Prism-Gateway): the packages in `src/` (with the operator console in `src/Prism.Gateway.WebUI`), `tests/`, `samples/`, `build/`, the Docker Compose deployment in `deploy/`, and the user documentation in [`docs/`](../../products/Prism-Gateway/docs/index.md). The code folder is also published on its own as the repository `oss-brewers/Prism-ModelGateway`, with the image `ghcr.io/oss-brewers/prism-modelgateway`; that repository carries no design documents.

The scripts in the suite's [`tools/`](../../tools/) folder keep these documents in step: `prism-gateway-plan.py` and `prism-gateway-traceability.py` check the plan and the matrix, `prism-gateway-docs.py` generates and checks the user documentation in the code folder, and `prism-gateway-figures.py` draws the figures. Edit the scripts, not the SVG files. The code folder's `build.ps1 status` and `release-check` read this folder, so they run only in the monorepo.
