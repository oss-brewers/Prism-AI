# Tools

Every script that the suite's documents use: the design documents under `design/` and the products' own `docs` folders. Each runs from any folder, finds the monorepo's root from its own place, and says in its first lines what it reads and writes. A generated file is changed by editing its source and running its script, never by hand.

## Figures and diagrams

| Script | Makes | From |
|---|---|---|
| `prism-design-diagrams.py` | Every diagram drawn in Mermaid: the `.svg` beside each `.mmd` in an `images` folder of `design/`, of `products/<product>/docs`, of `products/Prism-RAG/design`, or of `products/Prism-RAG/Prism-RAG/docs` | The `.mmd` sources. `--check` fails when an SVG is stale or a document still holds a Mermaid block; `extract` moves new Mermaid blocks out of the documents |
| `prism-suite-overview.py` | `design/architecture/images/prism-suite-overview.svg` | The script |
| `prism-suite-figures.py` | The other figures of the suite architecture, in `design/architecture/images` | The script |
| `prism-suite-page.py` | `design/architecture/prism-suite-at-a-glance.html` | The suite's SVG figures |
| `prism-agents-figures.py` | The figures of `design/Prism-Agents/architecture` and `design/Prism-Agents/design` | The script |
| `prism-gateway-figures.py` | The figures of `design/Prism-Gateway/architecture` and `design/Prism-Gateway/design` | The script |

The suite's, Prism-Agents' and Prism Gateway's figures are drawn by Python in the suite's figure style. Prism-RAG's and Prism AI Studio's diagrams, the plan diagrams of every component, and every diagram of the products' own documents are Mermaid sources rendered to SVG in the same colours.

## Plans and traceability

| Script | Checks, and generates |
|---|---|
| `prism-gateway-plan.py` | Prism Gateway's plan; `design/Prism-Gateway/implementation/09-traceability-matrix.md` |
| `prism-gateway-traceability.py` | `design/Prism-Gateway/design/11-requirements-traceability.md` |
| `prism-gateway-docs.py` | The generated reference pages of `products/Prism-Gateway/docs`, against the source. Run by the Gateway's pipeline with `--check` |
| `prism-rag-plan.py` | Prism-RAG's context-layer plan; `products/Prism-RAG/design/implementation/09-traceability-matrix.md` |
| `prism-studio-plan.py` | Prism AI Studio's plan; `design/Prism-Studio/implementation/14-traceability-matrix.md` |

Each takes `--check`, which writes nothing and fails when a generated file would change or the plan is inconsistent.

## Signing

`signing/New-PrismCodeSigningCertificate.ps1` creates the suite's self-signed code-signing certificate for development and CI; `signing/prism-ai-code-signing.cer` is its public part.

## Setting up

The Python scripts need Python 3.10 or later and nothing else. Rendering diagrams also needs Node.js 22, a Chrome or Edge, and once:

```
cd tools
npm ci
```

which installs `@mermaid-js/mermaid-cli` into `tools/node_modules` (not in git) without downloading a browser. `prism-design-diagrams.py` finds an installed Chrome or Edge, or the one the environment variable `PRISM_CHROME` names. Its `--check` needs neither Node.js nor a browser.

## Checking everything

```
python tools/prism-design-diagrams.py --check
python tools/prism-gateway-plan.py --check
python tools/prism-gateway-traceability.py --check
python tools/prism-gateway-docs.py --check
python tools/prism-rag-plan.py --check
python tools/prism-studio-plan.py --check
```
