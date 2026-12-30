"""Builds the shareable page "Prism AI suite at a glance" from the SVG figures in design/architecture/images.

Run:  python tools/prism-suite-page.py   (from any folder)
It writes design/architecture/prism-suite-at-a-glance.html, one self-contained file with every figure
inlined. Run the figure scripts first when a figure has changed:
    python tools/prism-suite-overview.py
    python tools/prism-suite-figures.py
Headings and captions are in the list below.
"""
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
IMG = ROOT / "design" / "architecture" / "images"
OUT = ROOT / "design" / "architecture" / "prism-suite-at-a-glance.html"

sections = [
    ("overview", "prism-suite-overview.svg", "Overview",
     None,
     "Who uses each layer (left), what each component owns (centre), the seams (arrows), "
     "the suite contract (right), and the foundation and operating model (bottom)."),
    ("request", "prism-suite-request.svg", "Request",
     "One request crosses every component, and survives a long wait for approval",
     "An employee asks a chat app that Prism AI Studio serves. Prism-Agents runs the published agent, retrieves from "
     "Prism-RAG as the employee, and calls the model through Prism Gateway, which records usage and cost. Once the "
     "Prism AI Workflow instance exists, at step 3, the run survives a restart, and while it is parked it holds no "
     "process. The approver decides in Studio's inbox. Architecture, section 5."),
    ("minimal-profile", "prism-suite-minimal-profile.svg", "Minimal profile",
     "The smallest deployment is Studio's host in one container, PostgreSQL and a model endpoint",
     "Prism-RAG is in it only when the deployment has a context layer. The Standard and Scale profiles add "
     "instances, object storage, a cache, a search store and a broker, for capacity only: none of them is needed "
     "for correctness. Architecture, section 7.1."),
    ("lineage", "prism-suite-lineage.svg", "Lineage",
     "Every answer, action and run can be walked back to its causes",
     "Each walk is one documented query, and every fact is also held in the one hash-chained audit trail "
     "of the deployment. Architecture, section 8.5."),
    ("order", "prism-suite-plan-order.svg", "Order of work",
     "The simplification plan's order, for four components",
     "Prism AI Workflow and Prism Gateway are built, and Prism-Agents is built on both, from Prism-RAG's code as it "
     "stood. The plan had Prism-RAG 1.0 ship as built first. Before anything was released, the owner decided that "
     "Prism-RAG is the context layer: the platform as built is a tag and not a release, the change is made and the "
     "duplicates are deleted. Nothing is released. Simplification plan, section 9, revised 30 December 2026; it has "
     "not been revised for Prism AI Studio."),
]


def inline(name, prefix):
    svg = (IMG / name).read_text(encoding="utf-8")
    w, h = re.search(r'viewBox="0 0 (\d+) (\d+)"', svg).groups()
    svg = re.sub(r' width="\d+" height="\d+"', "", svg, count=1)
    # marker ids must be unique once several figures share one document
    svg = re.sub(r'id="(\w+)"', rf'id="{prefix}-\1"', svg)
    svg = re.sub(r'url\(#(\w+)\)', rf'url(#{prefix}-\1)', svg)
    return svg.strip(), int(w)



# ---------------------------------------------------------------- the narrative (architecture, sections 1.1 to 1.5)
from html import escape as esc

P = {"ST": ("Prism AI Studio", "st"), "RAG": ("Prism-RAG", "rag"), "AG": ("Prism-Agents", "ag"),
     "WF": ("Prism AI Workflow", "wf"), "GW": ("Prism Gateway", "gw")}

questions = [
    ("What did it know?", "RAG", "Answers cite the passage, the document version and the source they came from."),
    ("What was it allowed to do?", "AG", "Tools, budgets and guardrails are set per tenant, and every action is recorded."),
    ("Who approved it?", "WF", "A person decides in one approval queue, with quorum, deadlines and segregation of duties."),
    ("Can that be shown afterwards?", None, "One audit trail, chained by hash, one model ledger, and one run id and trace from Studio's edge to every component."),
]
alone = [
    ("ST", "Not used alone: it composes the others. A visual canvas for agents, teams of agents, flows and context "
           "layers; publication as immutable versions; apps for end users (chat, API, webhooks, schedules, channels); "
           "accounts, workspaces and roles; one console.",
     "Nothing but the solutions to build.",
     "One host with roles, in which the engines run; Prism-RAG only when a deployment has a context layer."),
    ("AG", "Governed agents in a .NET application: limits and budgets, tools and MCP under policy, a code sandbox, "
           "guardrails, approvals of tool calls, an audit record, and an evaluation kit. Model access comes from "
           "Prism Gateway, which it carries.",
     "Knowledge, the end-user interface and authentication.",
     "An embedded library, or behind its optional server with an operator console."),
    ("WF", "Durable business processes, with or without AI: runs that survive restarts, approval gates, "
           "triggers on events between services, an event history for each run, and an operator console. "
           "Written in C# or as a JSON document. A model node reaches its model through Prism Gateway.",
     "Identity: the tenant comes from the authenticated caller.",
     "A library in your own service, or the reference host, on PostgreSQL or SQL Server stores."),
    ("RAG", "A knowledge backend: connectors and ingestion, document intelligence, templates with skills, compiled "
            "knowledge, retrieval as hybrid, graph, corrective or agentic strategies, cited answers and memory, behind "
            "a REST API, an MCP server and a .NET client.",
     "Documents and data sources, and the application that asks.",
     "An API and workers with Prism Gateway in process, and no screen."),
    ("GW", "Model access for any .NET code: providers and connections, a tenant's own credentials, a catalogue with "
           "capability checks, retry, fallback and rate limits, usage and cost for every call, quotas and a ledger.",
     "Provider credentials.",
     "An embedded library, with in-memory stores or PostgreSQL; or its own host, which serves models over HTTP in "
     "OpenAI's form, with an operator console."),
]
pairs = [
    (("AG", "WF"), "Durable, governed agents",
     "Each agent run is a Prism AI Workflow instance: it survives a restart at any step, a held tool call waits in "
     "the same approval queue as business workflow steps, and a workflow step can itself be a governed agent. "
     "Still inside your own application, with PostgreSQL as the only service besides a model provider.",
     "S1 and S6, tight."),
    (("AG", "RAG"), "Agents that know your content",
     "Agents retrieve passages with citations, use the search toolset and keep memory, as the user who asked, "
     "through Prism-RAG's API, MCP server or contracts in process. In one process, Prism-Agents also supplies the "
     "agent behind Prism-RAG's agentic strategy.",
     "S2, loose by default; S15, in process."),
    (("WF", "RAG"), "Processes that decide on evidence",
     "A business workflow asks for cited evidence, or a cited answer, before a step decides or a person approves.",
     "S5, loose."),
    (("WF", "GW"), "Model steps with a budget",
     "A workflow's model node asks Prism Gateway for its client, so a business process gets retry, fallback, usage "
     "and cost for each instance, and stops cleanly when a tenant's quota is spent. In one process, Prism-Agents "
     "and Prism-RAG share the same connections, ledger and quotas.",
     "S9, tight. Prism-Agents (S8) and Prism-RAG (S10) use the gateway the same way."),
]
paths = [
    ("AI solutions for an organisation, built without code", ["ST"],
     "Add Prism-RAG when a solution needs a context layer. Everything else comes with Studio."),
    ("A knowledge backend for your own application", ["RAG"],
     "Add Prism-Agents when your agents should use it, and Studio when people should build on it without code."),
    ("An AI feature in a .NET application", ["AG"],
     "Add Prism AI Workflow when runs must survive restarts or wait for approval, and Prism-RAG when agents need "
     "the organisation's knowledge."),
    ("A business process that must not lose its place", ["WF"],
     "Add Prism-Agents when a step should be done by an agent, and Prism-RAG when a step needs cited evidence."),
    ("Several model providers under one budget", ["GW"],
     "Add Prism-Agents when calls become agents, and Prism AI Workflow when they become steps of a process."),
]


def tag(k):
    name, cls = P[k]
    return f'<span class="tag {cls}">{name}</span>'


q_html = "".join(
    f'<div class="q"><h3>{esc(q)}</h3><p>{esc(t)}</p>'
    f'<div>{tag(k) if k else "<span class=\"tag all\">The whole suite</span>"}</div></div>'
    for q, k, t in questions)
alone_html = "".join(
    f'<article class="card"><h3 class="{P[k][1]}">{P[k][0]}</h3><p>{esc(o)}</p>'
    f'<dl><dt>You bring</dt><dd>{esc(b)}</dd><dt>It runs as</dt><dd>{esc(r)}</dd></dl></article>'
    for k, o, b, r in alone)
pairs_html = "".join(
    f'<article class="card"><div>{tag(a)}<span class="plus">+</span>{tag(b)}</div><h3>{esc(h)}</h3>'
    f'<p>{esc(t)}</p><p class="seam">{esc(seam)}</p></article>'
    for (a, b), h, t, seam in pairs)
paths_html = "".join(
    f'<li><span class="from">{esc(f)}</span><span class="arrow" aria-hidden="true">→</span>'
    f'<span>{"".join(tag(k) for k in ks)}</span><span class="next">{esc(n)}</span></li>'
    for f, ks, n in paths)

STORY = f"""<section id="suite" class="story">
<h2>Before AI acts for an organisation, the suite answers four questions</h2>
<p class="lead">The Prism AI suite gives a .NET organisation AI that runs on its own infrastructure and that it can
hold to account: solutions that people build without code, answers that cite their sources, agents whose every
action is bounded and recorded, model use that is metered and capped, and work that survives restarts and waits
for people. It needs PostgreSQL and a model endpoint, and nothing else.</p>
<div class="qs">{q_html}</div>
<p class="lead">Five components become a suite because they share what an operator and an auditor care about: one
workspace as the tenant of every component, one run id and one trace across them, one approval queue, one model
ledger, one audit trail and one database. Whoever runs it sees one system, through one console, with one of each
thing.</p>
</section>
<section id="alone" class="story">
<h2>Each component works on its own</h2>
<p class="lead">Each engine works alone, and Studio composes them. A feature that needs an absent component is
switched off with a clear message, and nothing else fails.</p>
<div class="cards">{alone_html}</div>
<h2 class="sub">Two engines together add what neither has alone</h2>
<div class="cards">{pairs_html}</div>
<h2 class="sub">All together: build without code, run on governed engines</h2>
<p class="lead">Prism AI Studio is the front door. A builder draws agents, teams, flows and, when needed, a context
layer, and publishes them as immutable versions that the engines read themselves: Prism-Agents decides what each
agent may do, Prism AI Workflow keeps each run alive, Prism-RAG supplies knowledge, and Prism Gateway carries and
meters every model call. The operator runs one container with PostgreSQL in the smallest profile, with one console,
one backup, one audit trail and one tested release of all five, and an auditor can walk back from any answer,
action or run to its causes and the version that ran. <a href="#request">Follow one request through the suite.</a></p>
</section>
<section id="start" class="story">
<h2>Start with one product and grow into the rest</h2>
<p class="lead">The seams are named and the contract is shared, so a second component is designed to join the first
without a migration: the same tenant id, the same database with a schema of its own, the same telemetry names.</p>
<ol class="paths">{paths_html}</ol>
<p class="note">This is the target, and on 30 December 2026 nothing of it is released: not the suite, and not any of
its five components. Version 1.0.0 in the sources and the repository's tag v1.0.0 name the version being prepared, and
neither is a release. All five are built on .NET 11. Prism AI Studio's plan is done; Prism-Agents and Prism Gateway are
built, with work packages still in review; Prism AI Workflow has made the suite's changes for its release 1.0.0.
Prism-RAG was first built as a whole platform; before anything was released, the owner decided that it is the suite's
context layer, and the code has been changed accordingly. The platform as first built is kept under a tag and was
never released.</p>
</section>"""

NAV = [("overview", "Overview"), ("suite", "The suite"), ("alone", "Alone or together"), ("start", "Where to start"),
       ("request", "Request"), ("minimal-profile", "Minimal profile"), ("lineage", "Lineage"), ("order", "Order of work")]
nav = "".join(f'<a href="#{sid}">{label}</a>' for sid, label in NAV)
body = []
for i, (sid, file, label, heading, caption) in enumerate(sections):
    svg, w = inline(file, sid)
    head = f"<h2>{heading}</h2>" if heading else ""
    body.append(f'<section id="{sid}"{" class=first" if i == 0 else ""}>{head}<figure>'
                f'<div class="scroll" style="--w:{w}px">{svg}</div>'
                f'<figcaption>{caption}</figcaption></figure></section>')
body.insert(1, STORY)

html = f'''<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Prism AI suite at a glance</title>
<meta name="claude:search" content="An illustrated architecture page for the Prism AI suite of five .NET components: Prism AI Studio, Prism-Agents, Prism AI Workflow, Prism-RAG and Prism Gateway. It explains what the suite offers as a whole, what each component offers alone and in pairs, and where to start. Five diagrams show the layers and seams, one request end to end as a sequence diagram, the minimal one-container deployment, audit lineage, and the seven-phase order of the simplification plan. Looks like an architecture poster: a dark blue title band over large white diagram cards.">
<link rel="preconnect" href="https://fonts.googleapis.com">
<link href="https://fonts.googleapis.com/css2?family=Red+Hat+Display:wght@700&family=Red+Hat+Text:wght@400;600&display=swap" rel="stylesheet">
<style>
:root{{color-scheme:light dark;--bg:light-dark(#f4f6fb,#070f26);--ink:light-dark(#111827,#e5e9f2);--muted:light-dark(#4b5563,#a7b0c4);--band:#0b1f4b;--accent:#e0115f;--line:light-dark(#dfe3ec,#1f2d52)}}
:root[data-theme=light]{{color-scheme:light}}:root[data-theme=dark]{{color-scheme:dark}}
*{{box-sizing:border-box;min-width:0}}
body{{margin:0;background:var(--bg);color:var(--ink);font:16px/1.55 "Red Hat Text",system-ui,sans-serif;overflow-x:clip}}
html{{scroll-padding-top:72px;scroll-behavior:smooth}}
@media(prefers-reduced-motion:reduce){{html{{scroll-behavior:auto}}}}
header{{background:var(--band);color:#fff;padding:40px 20px 96px}}
header>div,main,footer>div{{max-width:1240px;margin:0 auto}}
h1{{font:700 clamp(32px,5vw,52px)/1.05 "Red Hat Display",system-ui,sans-serif;margin:0 0 14px}}
header p{{margin:0;max-width:68ch;font-size:17px;color:#d6def0}}
header b{{color:#fff}}
nav{{display:flex;gap:8px;margin-top:22px;overflow-x:auto;padding-bottom:4px}}
nav a{{flex:none;color:#fff;text-decoration:none;font-weight:600;font-size:14px;padding:10px 14px;border:1px solid rgba(255,255,255,.35);border-radius:999px;min-height:44px;display:flex;align-items:center}}
nav a:hover,nav a:focus-visible{{background:rgba(255,255,255,.14);outline:2px solid #fff;outline-offset:2px}}
main{{padding:0 20px}}
section{{margin-top:56px}}
section.first{{margin-top:-64px}}
h2{{font:700 clamp(22px,2.6vw,30px)/1.15 "Red Hat Display",system-ui,sans-serif;margin:0 0 16px;max-width:36ch}}
figure{{margin:0}}
.scroll{{overflow-x:auto;border-radius:18px;box-shadow:0 10px 40px rgba(11,31,75,.18);background:#fff;max-width:var(--w)}}
svg{{display:block;width:100%;height:auto}}
figcaption{{color:var(--muted);font-size:15px;margin:14px 4px 0;max-width:80ch}}
@media(max-width:980px){{svg{{width:calc(var(--w) * .72);max-width:none}}figcaption::before{{content:"Scroll sideways to see the whole figure. "}}}}
.story h2{{max-width:30ch}}.story h2.sub{{margin-top:44px}}
.lead{{max-width:72ch;font-size:17px;margin:0 0 20px}}.lead a{{color:inherit;font-weight:600}}
:root{{--st:light-dark(#be185d,#f9a8d4);--rag:light-dark(#6d28d9,#c4b5fd);--ag:light-dark(#1d4ed8,#93c5fd);--wf:light-dark(#b45309,#fcd34d);--gw:light-dark(#0f766e,#5eead4);--card:light-dark(#ffffff,#0f1b3d)}}
.qs,.cards{{display:grid;gap:16px;grid-template-columns:repeat(auto-fit,minmax(min(100%,260px),1fr));margin:0 0 24px}}
.cards{{grid-template-columns:repeat(auto-fit,minmax(min(100%,320px),1fr))}}
.q,.card{{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:20px}}
.q h3{{font:700 20px/1.2 "Red Hat Display",system-ui,sans-serif;margin:0 0 8px}}
.q p,.card p{{margin:0 0 12px}}
.card h3{{font:700 21px/1.2 "Red Hat Display",system-ui,sans-serif;margin:8px 0 10px}}
h3.st{{color:var(--st)}}h3.rag{{color:var(--rag)}}h3.ag{{color:var(--ag)}}h3.wf{{color:var(--wf)}}h3.gw{{color:var(--gw)}}
.tag{{display:inline-block;font-size:13px;font-weight:600;padding:3px 10px;border-radius:999px;border:1.5px solid currentColor}}
.tag.st{{color:var(--st)}}.tag.rag{{color:var(--rag)}}.tag.ag{{color:var(--ag)}}.tag.wf{{color:var(--wf)}}.tag.gw{{color:var(--gw)}}.tag.all{{color:var(--ink)}}
.plus{{margin:0 6px;color:var(--muted);font-weight:600}}
dl{{margin:0;display:grid;grid-template-columns:auto 1fr;gap:6px 12px;font-size:15px}}
dt{{color:var(--muted);font-weight:600}}dd{{margin:0}}
.seam{{color:var(--muted);font-size:14px}}
.paths{{list-style:none;padding:0;margin:0 0 20px;display:grid;gap:12px}}
.paths li{{display:grid;grid-template-columns:minmax(0,1.3fr) auto auto minmax(0,2fr);gap:14px;align-items:center;background:var(--card);border:1px solid var(--line);border-radius:14px;padding:16px 20px}}
.from{{font-weight:600}}.arrow{{color:var(--muted)}}.next{{color:var(--muted);font-size:15px}}
@media(max-width:720px){{.paths li{{grid-template-columns:1fr;gap:6px}}.arrow{{display:none}}}}
.note{{color:var(--muted);font-size:15px;max-width:80ch;border-left:3px solid var(--accent);padding-left:14px}}
footer{{padding:28px 20px 48px;color:var(--muted);font-size:14px;border-top:1px solid var(--line);margin-top:56px}}
footer span{{color:var(--accent);font-weight:600}}
</style>
</head>
<body>
<header><div>
<h1>Prism AI suite at a glance</h1>
<p><b>Self-hosted AI that a .NET organisation can hold to account:</b> solutions built without code, answers that cite their sources, agents whose every action is bounded and recorded, model use that is metered and capped, and work that survives restarts and waits for people. Five components: Prism AI Studio composes the rest; Prism-Agents uses Prism AI Workflow and Prism-RAG; every component reaches models through Prism Gateway.</p>
<nav aria-label="Figures">{nav}</nav>
</div></header>
<main>
{chr(10).join(body)}
</main>
<footer><div>From <i>Prism AI Suite: Strategic Product Architecture</i>, draft 0.5, and <i>Prism AI Suite: Simplification Plan</i>, draft 0.4, both as revised on 30 December 2026. <span>Sixteen suite-level decisions are recorded, and one question is open.</span></div></footer>
</body>
</html>
'''
OUT.write_text(html, encoding="utf-8")
print("wrote", OUT, len(html))
