# The extraction spikes (WP-0.8)

A throw-away solution, not shipped and not part of `Prism.Agents.slnx`. Each part that the design extracts from Prism-RAG is lifted here into a project of its own, built with the solution's settings (net11.0, warnings as errors), with Prism-RAG's identifiers, port exceptions and plugin registrations replaced by the types of WP-0.3. Beside each part is a test project with the tests the part passed in Prism-RAG, unchanged but for namespaces and the changes marked `Spike:` in the code. The findings, part by part, are in the [extraction record](../../../../../design/Prism-Agents/implementation/extraction-record.md).

The source is Prism-RAG's code in this repository at commit `dfcd05ab` (Prism-RAG last changed at `aa0e3ad7`; no uncommitted changes under `products/Prism-RAG/`), not a released Prism-RAG 1.0: the owner decided on 2026-12-23 to run the spikes now and to re-check each part when Prism-RAG 1.0 ships (WP-9.5).

| Part | Project | Its parity tests | Needs |
|---|---|---|---|
| Tool governance | `Prism.Agents.Spikes.Tools` | `Prism.Agents.Spikes.Tools.Tests` | — |
| The outbound guard | `Prism.Agents.Spikes.Net` | `Prism.Agents.Spikes.Net.Tests` | loopback sockets |
| The MCP client | `Prism.Agents.Spikes.Mcp` (uses the two above, as Prism-RAG's does) | `Prism.Agents.Spikes.Mcp.Tests` | an in-process MCP server (ASP.NET Core) |
| The sandbox | `Prism.Agents.Spikes.Sandbox` | `Prism.Agents.Spikes.Sandbox.Tests` | a Docker engine, with `python:3.13-slim` and `node:22-slim` at the digests `ContainerSandbox` pins |
| The audit chain | `Prism.Agents.Spikes.Audit` | `Prism.Agents.Spikes.Audit.Tests` | a Docker engine, for PostgreSQL through Testcontainers |

Run from this folder:

```powershell
dotnet build Prism.Agents.Spikes.Extraction.slnx        # every project, warnings as errors
dotnet build Prism.Agents.Spikes.Sandbox/Prism.Agents.Spikes.Sandbox.csproj   # one part alone: it references the abstractions and its own packages only
dotnet test --solution Prism.Agents.Spikes.Extraction.slnx --no-build
```

The packages only the spikes use (`ModelContextProtocol`, `Docker.DotNet.Enhanced`, `Microsoft.Extensions.Http`) are pinned in this folder's `Directory.Packages.props`, at Prism-RAG's versions; the work package that moves a part adds its package to the solution's. The folders are not named `src` or `tests`, so the source and test rules of the root's build files (the public-API baseline, the banned symbols, `InternalsVisibleTo`) do not apply, and the gates of `build.ps1` do not read this solution.
