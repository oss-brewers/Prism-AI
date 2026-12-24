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
     "Who uses each layer (left), what each layer owns (centre), the seams S1 to S10 (arrows), "
     "the suite contract (right), and the foundation and operating model (bottom)."),
    ("request", "prism-suite-request.svg", "Request",
     "One request crosses all four components, and survives a long wait for approval",
     "An assistant answers with knowledge and one tool call that a person must approve. Once the "
     "Prism AI Workflow instance exists, at step 3, the run survives a restart, and while it is parked it holds "
     "no process. Every model call passes Prism Gateway, which records its usage and cost. The approver sees "
     "the request in the same queue as business-workflow approvals. Architecture, section 5."),
    ("minimal-profile", "prism-suite-minimal-profile.svg", "Minimal profile",
     "The smallest deployment is one container, PostgreSQL and a model endpoint",
     "The Standard and Scale profiles add instances, object storage, a cache, a search store and a broker, "
     "for capacity only: none of them is needed for correctness. Architecture, section 7.1."),
    ("lineage", "prism-suite-lineage.svg", "Lineage",
     "Every answer, action and run can be walked back to its causes",
     "Each walk is one documented query, and every fact is also held in the one hash-chained audit trail "
     "of the deployment. Architecture, section 8.5."),
    ("order", "prism-suite-plan-order.svg", "Order of work",
     "Seven phases, and every duplicate that is left is in Prism-RAG",
     "Prism AI Workflow and Prism Gateway are built, and Prism-Agents is built on both against Prism-RAG's current "
     "code. Prism-RAG 1.0 ships as built first; its next release adopts the other three and deletes the duplicates. "
     "Simplification plan, section 9."),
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

P = {"RAG": ("Prism-RAG", "rag"), "AG": ("Prism-Agents", "ag"), "WF": ("Prism AI Workflow", "wf"),
     "GW": ("Prism Gateway", "gw")}

questions = [
    ("What did it know?", "RAG", "Answers cite the passage, the document version and the source they came from."),
    ("What was it allowed to do?", "AG", "Tools, budgets and guardrails are set per tenant, and every action is recorded."),
    ("Who approved it?", "WF", "A person decides in one approval queue, with quorum, deadlines and segregation of duties."),
    ("Can that be shown afterwards?", None, "One audit trail, chained by hash, one model ledger, and one run id and trace across every component."),
]
alone = [
    ("WF", "Durable business processes, with or without AI: runs that survive restarts, approval gates, "
           "triggers on events between services, an event history for each run, and an operator console. "
           "Written in C# or as a JSON document. A model node reaches its model through Prism Gateway.",
     "Identity: the tenant comes from the authenticated caller.",
     "A library in your own service, or the reference host, on PostgreSQL or SQL Server stores."),
    ("AG", "Governed agents in a .NET application: limits and budgets, tools and MCP under policy, a code sandbox, "
           "guardrails, approvals of tool calls, an audit record, and an evaluation kit. Model access comes from "
           "Prism Gateway, which it carries.",
     "Knowledge, the end-user interface and authentication.",
     "An embedded library that needs only a model provider, in which runs are not durable; or behind its optional "
     "server, with an operator console."),
    ("RAG", "A knowledge platform: connectors and ingestion, retrieval that cites its sources, memory, assistants, "
            "search apps, a visual canvas, a web client, workspaces and roles, and REST, OpenAI-compatible and MCP "
            "interfaces.",
     "Documents and data sources.",
     "A self-hosted platform. In the target it carries the other three components inside it, so one install "
     "brings the whole suite."),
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
     "Agents in your application retrieve passages with citations, and keep memory, through Prism-RAG's API or "
     "MCP server. Your application keeps its own interface.",
     "S2, loose."),
    (("WF", "RAG"), "Processes that decide on evidence",
     "A business workflow asks for cited evidence before a step decides or a person approves. In return, "
     "Prism-RAG runs its ingestion and compilation pipelines on Prism AI Workflow.",
     "S5, loose, works today. S4, tight, the default after Prism-RAG 1.0."),
    (("WF", "GW"), "Model steps with a budget",
     "A workflow's model node asks Prism Gateway for its client, so a business process gets retry, fallback, usage "
     "and cost for each instance, and stops cleanly when a tenant's quota is spent. In one process, Prism-Agents "
     "shares the same connections, ledger and quotas.",
     "S9, tight. Prism-Agents uses the gateway the same way at every step (S8)."),
]
paths = [
    ("Several model providers under one budget", ["GW"],
     "Add Prism-Agents when calls become agents, and Prism AI Workflow when they become steps of a process."),
    ("A business process that must not lose its place", ["WF"],
     "Add Prism-Agents when a step should be done by an agent, and Prism-RAG when a step needs cited evidence."),
    ("An AI feature in a .NET application", ["AG"],
     "Add Prism AI Workflow when runs must survive restarts or wait for approval, and Prism-RAG when agents need "
     "the organisation's knowledge."),
    ("Cited answers for the people of an organisation", ["RAG"],
     "Nothing to add: the agent, run and model layers come with it."),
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
hold to account: answers that cite their sources, agents whose every action is bounded and recorded, model use
that is metered and capped, and work that survives restarts and waits for people. It needs PostgreSQL and a model endpoint, and nothing else.</p>
<div class="qs">{q_html}</div>
<p class="lead">Four components become a suite because they share what an operator and an auditor care about: one
tenant, one run id and one trace across every component, one approval queue, one model ledger, one audit trail and
one database. Whoever runs it sees one system with one of each thing.</p>
</section>
<section id="alone" class="story">
<h2>Each component works on its own</h2>
<p class="lead">A feature that needs an absent product is switched off with a clear message, and nothing else fails.</p>
<div class="cards">{alone_html}</div>
<h2 class="sub">Two together add what neither has alone</h2>
<div class="cards">{pairs_html}</div>
<h2 class="sub">All together: one front door, one set of rules, runs that never lose their place</h2>
<p class="lead">Prism-RAG is the front door, Prism-Agents decides what each agent may do, Prism AI Workflow keeps
each run alive, and Prism Gateway carries and meters every model call. An agent behaves the same in a Prism-RAG
assistant, as a step of a business workflow, or in a developer's own application. The operator runs one container
with PostgreSQL in the smallest profile, with one backup, one audit trail and one tested release of all four, and an
auditor can walk back from any answer, action or run to its causes. <a href="#request">Follow one request through
all four.</a></p>
</section>
<section id="start" class="story">
<h2>Start with one product and grow into the rest</h2>
<p class="lead">The seams are named and the contract is shared, so a second product is designed to join the first
without a migration: the same tenant id, the same database with a schema of its own, the same telemetry names.</p>
<ol class="paths">{paths_html}</ol>
<p class="note">This is the target, and on 24 December 2026 most of it is built but nothing is released. Prism Gateway is
built as 1.0.0-alpha.1; Prism AI Workflow has made the suite's changes for its release 1.0.0; Prism-Agents is built and
in review on both; and Prism-RAG is built and waiting for its release 1.0, with an agent runtime, model gateway and
run host of its own. The last combinations arrive as Prism-RAG adopts the other three after that release.</p>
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
<meta name="claude:search" content="An illustrated architecture page for the Prism AI suite of four .NET components: Prism-RAG, Prism-Agents, Prism AI Workflow and Prism Gateway. It explains what the suite offers as a whole, what each component offers alone and in pairs, and where to start. Five diagrams show the layers and seams, one request end to end as a sequence diagram, the minimal one-container deployment, audit lineage, and the seven-phase order of the simplification plan. Looks like an architecture poster: a dark blue title band over large white diagram cards.">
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
:root{{--rag:light-dark(#6d28d9,#c4b5fd);--ag:light-dark(#1d4ed8,#93c5fd);--wf:light-dark(#b45309,#fcd34d);--gw:light-dark(#0f766e,#5eead4);--card:light-dark(#ffffff,#0f1b3d)}}
.qs,.cards{{display:grid;gap:16px;grid-template-columns:repeat(auto-fit,minmax(min(100%,260px),1fr));margin:0 0 24px}}
.cards{{grid-template-columns:repeat(auto-fit,minmax(min(100%,320px),1fr))}}
.q,.card{{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:20px}}
.q h3{{font:700 20px/1.2 "Red Hat Display",system-ui,sans-serif;margin:0 0 8px}}
.q p,.card p{{margin:0 0 12px}}
.card h3{{font:700 21px/1.2 "Red Hat Display",system-ui,sans-serif;margin:8px 0 10px}}
h3.rag{{color:var(--rag)}}h3.ag{{color:var(--ag)}}h3.wf{{color:var(--wf)}}h3.gw{{color:var(--gw)}}
.tag{{display:inline-block;font-size:13px;font-weight:600;padding:3px 10px;border-radius:999px;border:1.5px solid currentColor}}
.tag.rag{{color:var(--rag)}}.tag.ag{{color:var(--ag)}}.tag.wf{{color:var(--wf)}}.tag.gw{{color:var(--gw)}}.tag.all{{color:var(--ink)}}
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
<p><b>Self-hosted AI that a .NET organisation can hold to account:</b> answers that cite their sources, agents whose every action is bounded and recorded, model use that is metered and capped, and work that survives restarts and waits for people. Four components: Prism-RAG uses Prism-Agents, Prism-Agents uses Prism AI Workflow, and all three reach models through Prism Gateway.</p>
<nav aria-label="Figures">{nav}</nav>
</div></header>
<main>
{chr(10).join(body)}
</main>
<footer><div>From <i>Prism AI Suite: Strategic Product Architecture</i>, draft 0.4, 24 December 2026, and <i>Prism AI Suite: Simplification Plan</i>, draft 0.4. <span>Nine suite-level decisions are taken, and two questions are open.</span></div></footer>
</body>
</html>
'''
OUT.write_text(html, encoding="utf-8")
print("wrote", OUT, len(html))
