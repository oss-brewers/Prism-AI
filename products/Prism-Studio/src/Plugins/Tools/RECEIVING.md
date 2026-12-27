# Receiving: src/Plugins/Tools

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | `Plugins/Tools/*` other than the retrieval shell: web search, web page, send email, scholar search, execute SQL; each becomes `Prism.Studio.Plugins.Tools.<Name>` |
| Moved by | Prism-RAG's work package C3.3 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T7.5 (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, each moved project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

This folder holds no project yet: each moved plugin keeps its own project, renamed on arrival.

## Received (Prism-RAG C3.3, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/PrismRag.Plugins.Tools.*`: the eight tool plugins (code, email, HTTP, MCP, retrieval, scholar, SQL, web), and `Received/PrismRag.Plugins.Tools.Tests`, their tests. The retrieval tool is the shell that formats Prism-RAG's retrieval toolset for an agent; the toolset stays in Prism-RAG, published by its C5.7. Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Namespaces are as they were. Nothing here is compiled (`Received/**`).

`Received/PrismRag.Plugins.Tools.Tests/Parity`: parity class (d) of Prism-RAG's context-layer plan, which compares the retrieval tools' formatted output for scripted calls with what the platform gave at its fixed point (`agentic.json`, its fixture). Prism-RAG keeps the toolset; the formatting it was recorded through is this shell's, so its comparison is made here (Prism-RAG's C3.3). It needs Prism-RAG's parity corpus (`FixtureCorpus`) to run.

## Adapted (Studio T7.5, 2026-12-27)

Re-seated as tool sources (`IToolSource`, L05, section 7), each a project of its own registered by an `IStudioPlugin`: `Prism.Studio.Plugins.Tools.Web` (`web_search` over a search service with a SearXNG-style JSON interface; `web_page`, a page's main text, without Prism-RAG's HTML parser), `Prism.Studio.Plugins.Tools.Email` (`send_email`), `Prism.Studio.Plugins.Tools.Scholar` (`scholar_search`: Wikipedia, arXiv, PubMed, GitHub) and `Prism.Studio.Plugins.Tools.Sql` (`execute_sql`, PostgreSQL only: MySQL's driver is not one of Studio's packages). Every HTTP call goes through the guarded client. Their tests are `tests/Prism.Studio.Plugins.Tools.Tests`, with the moved SQL cases. The HTTP request node and the code node became the node pack's (`Prism.Studio.Nodes.Types`); the MCP plugin is superseded by Prism-Agents' MCP tools, which Studio's runtime uses since T2.6; their received code and tests are deleted. Still waiting here: the retrieval shell (`Received/PrismRag.Plugins.Tools.Retrieval`) and the tests that cover it, which the context layer adapts (T10).
