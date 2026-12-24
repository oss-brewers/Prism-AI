"""Generates prism-suite-overview.svg, the pictorial view in prism-suite-architecture.md (figure 1).

Run:  python tools/prism-suite-overview.py   (from any folder)
It writes design/architecture/images/prism-suite-overview.svg. Edit the content here
(layers, seams, contract) rather than the SVG itself.
"""
import sys
from pathlib import Path
from xml.sax.saxutils import escape

OUT = sys.argv[1] if len(sys.argv) > 1 else str(Path(__file__).resolve().parent.parent / "design" / "architecture" / "images" / "prism-suite-overview.svg")
W, H = 1440, 1335
FONT = "Segoe UI, -apple-system, Helvetica, Arial, sans-serif"
INK, MUTED, FAINT = "#111827", "#4B5563", "#6B7280"
SEAM, TARGET = "#374151", "#9CA3AF"

o = []
def add(s): o.append(s)

def text(x, y, s, size=12, fill=INK, weight="normal", anchor="start", style="", extra=""):
    st = f' font-style="{style}"' if style else ""
    add(f'<text x="{x}" y="{y}" font-size="{size}" fill="{fill}" font-weight="{weight}" '
        f'text-anchor="{anchor}"{st} {extra}>{escape(s)}</text>')

def tw(s, size=12):
    # rough width estimate for a sans-serif face
    narrow = sum(1 for c in s if c in "ilI.,:;'|· ")
    wide = sum(1 for c in s if c in "MWmw")
    n = len(s) - narrow - wide
    return size * (0.56 * n + 0.30 * narrow + 0.82 * wide)

def chips(x, y, items, stroke, fill="#FFFFFF", color=INK, size=12, h=24, gap=8):
    cx = x
    for s in items:
        w = tw(s, size) + 22
        add(f'<rect x="{cx:.1f}" y="{y}" width="{w:.1f}" height="{h}" rx="{h/2}" fill="{fill}" stroke="{stroke}"/>')
        text(f"{cx + w/2:.1f}", y + h/2 + size*0.36, s, size, color, anchor="middle")
        cx += w + gap
    return cx - gap

def arrow(x1, y1, x2, y2, kind="tight"):
    if kind == "tight":
        add(f'<line x1="{x1}" y1="{y1}" x2="{x2}" y2="{y2}" stroke="{SEAM}" stroke-width="2" marker-end="url(#arr)"/>')
    elif kind == "loose":
        add(f'<line x1="{x1}" y1="{y1}" x2="{x2}" y2="{y2}" stroke="{SEAM}" stroke-width="2" stroke-dasharray="7 5" marker-end="url(#arr)"/>')
    else:
        add(f'<line x1="{x1}" y1="{y1}" x2="{x2}" y2="{y2}" stroke="{TARGET}" stroke-width="2" stroke-dasharray="2 4" stroke-linecap="round" marker-end="url(#arrg)"/>')

def seam_label(x, y, sid, what, how, target=False):
    c = TARGET if target else INK
    add(f'<text x="{x}" y="{y}" font-size="12.5" fill="{c}"><tspan font-weight="700">{sid}</tspan>'
        f'<tspan dx="6">{escape(what)}</tspan></text>')
    text(x, y + 16, how, 11.5, TARGET if target else FAINT)

def person(cx, cy, color):
    add(f'<circle cx="{cx}" cy="{cy-7}" r="7" fill="none" stroke="{color}" stroke-width="2"/>')
    add(f'<path d="M{cx-12} {cy+14} q0 -12 12 -12 q12 0 12 12" fill="none" stroke="{color}" stroke-width="2"/>')

# ---------------------------------------------------------------- canvas
add(f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {W} {H}" width="{W}" height="{H}" '
    f'font-family="{FONT}" role="img" aria-label="Prism AI suite: Prism-RAG uses Prism-Agents, which uses Prism AI Workflow, and all three reach models through Prism Gateway; '
    f'ten seams connect them, a suite contract crosses every seam, and all four stand on .NET, Microsoft Agent Framework, PostgreSQL and OpenTelemetry.">')
add('<title>Prism AI suite at a glance</title>')
add('<defs>'
    f'<marker id="arr" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path d="M0 0L10 5L0 10z" fill="{SEAM}"/></marker>'
    f'<marker id="arrg" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path d="M0 0L10 5L0 10z" fill="{TARGET}"/></marker>'
    f'<marker id="arra" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path d="M0 0L10 5L0 10z" fill="{FAINT}"/></marker>'
    '</defs>')
add(f'<rect x="0" y="0" width="{W}" height="{H}" rx="18" fill="#FFFFFF" stroke="#E5E7EB"/>')

text(40, 50, "Prism AI suite at a glance", 24, INK, "700")
text(40, 74, "Four components in four layers. Dependencies point down; tenant, run, trace and audit cross every seam.", 13.5, MUTED)

# legend
lx, ly = 935, 46
arrow(lx, ly, lx + 42, ly, "tight");  text(lx + 52, ly + 4, "tight: in process, same release", 12, MUTED)
arrow(lx, ly + 22, lx + 42, ly + 22, "loose"); text(lx + 52, ly + 26, "loose: HTTP or MCP", 12, MUTED)
arrow(lx + 240, ly + 22, lx + 282, ly + 22, "target"); text(lx + 292, ly + 26, "target: not built yet", 12, MUTED)

# suite boundary
SX, SY, SW, SH = 262, 100, 1153, 1022
add(f'<rect x="{SX}" y="{SY}" width="{SW}" height="{SH}" rx="16" fill="#FAFAFB" stroke="#D1D5DB" stroke-dasharray="6 4"/>')
text(SX + 18, SY + 22, "PRISM AI SUITE", 11, FAINT, "700", extra='letter-spacing="1.5"')

# ---------------------------------------------------------------- layers
LX, LW, LH = 320, 660, 180
layers = [
    dict(y=135, name="Prism-RAG", role="KNOWLEDGE AND EXPERIENCE", color="#6D28D9", tint="#F5F3FF", chip="#C4B5FD",
         job="Know what the organisation's content says, and give people a place to use it.",
         row1=["Connectors and ingestion", "Document intelligence", "Retrieval with citations", "Memory"],
         row2=["Assistants and canvas", "Web client", "Workspaces and identity", "REST · OpenAI · MCP API"],
         foot="Platform: API, workers, web client, CLI  ·  Apache-2.0  ·  19 of 131 work packages done, 1.0 not yet published  ·  PrismAI.RAG.*"),
    dict(y=395, name="Prism-Agents", role="AGENTS", color="#1D4ED8", tint="#EFF6FF", chip="#93C5FD",
         job="Decide what an agent may do, and record what it did.",
         row1=["Limits, budgets, loop control", "Tools and MCP", "Code sandbox", "Guardrails"],
         row2=["Step journal", "Tenant policy and quotas", "Audit trail", "Evaluation kit", "Server and console"],
         foot="Libraries, server, console  ·  Apache-2.0  ·  built: 11 of 96 work packages done, 83 in review  ·  PrismAI.Agents.*"),
    dict(y=655, name="Prism AI Workflow", role="RUNS", color="#B45309", tint="#FFFBEB", chip="#FCD34D",
         job="Keep work alive across restarts, waits and approvals.",
         row1=["Leases and checkpoints", "Approvals and queue", "Run event history", "Triggers and waits"],
         row2=["Operator console", "C# and JSON authoring", "Retries, cancel, drain", "PostgreSQL stores"],
         foot="Library, reference host, console  ·  Apache-2.0  ·  1.0.0 built, not released; was Prism Flowline 1.1.1  ·  PrismAI.Workflow.*"),
    dict(y=915, name="Prism Gateway", role="MODEL ACCESS", color="#0F766E", tint="#F0FDFA", chip="#5EEAD4",
         job="Reach any model under one set of rules, and account for every call.",
         row1=["Providers and connections", "Catalogue and routes", "Retry and fallback", "Rate limits"],
         row2=["Usage, cost and ledger", "Quotas per tenant", "OpenAI-shaped host", "Console and CLI"],
         foot="Libraries, optional host, console  ·  Apache-2.0  ·  1.0.0-alpha.1: 45 of 62 work packages done  ·  PrismAI.Gateway.*"),
]
for L in layers:
    y = L["y"]
    add(f'<rect x="{LX}" y="{y}" width="{LW}" height="{LH}" rx="12" fill="{L["tint"]}" stroke="{L["color"]}" stroke-width="1.5"/>')
    add(f'<path d="M{LX} {y+44} V{y+12} a12 12 0 0 1 12 -12 H{LX+LW-12} a12 12 0 0 1 12 12 V{y+44} Z" fill="{L["color"]}"/>')
    text(LX + 20, y + 29, L["name"], 19, "#FFFFFF", "700")
    text(LX + LW - 18, y + 28, "LAYER  ·  " + L["role"], 11, "#FFFFFF", "600", "end", extra='letter-spacing="1.2" opacity="0.9"')
    text(LX + 20, y + 68, L["job"], 13.5, "#1F2937", style="italic")
    e1 = chips(LX + 20, y + 82, L["row1"], L["chip"])
    e2 = chips(LX + 20, y + 114, L["row2"], L["chip"])
    assert e1 < LX + LW - 12 and e2 < LX + LW - 12, (L["name"], e1, e2)
    text(LX + 20, y + 163, L["foot"], 11.5, MUTED)

# ---------------------------------------------------------------- seams between adjacent layers
# gap 1: 315..395   gap 2: 575..655   gap 3: 835..915
arrow(450, 316, 450, 393, "tight");  seam_label(462, 350, "S3", "runs its agents on", "library, in process · after RAG 1.0")
arrow(750, 394, 750, 317, "loose");  seam_label(762, 350, "S2", "asks for knowledge", "REST API · MCP server")
arrow(410, 576, 410, 653, "tight");  seam_label(422, 610, "S1", "hosts durable runs on", "run-host port, embedded")
arrow(645, 654, 645, 577, "tight");  seam_label(657, 610, "S6", "agent as a workflow step", "node type ships with Prism-Agents")
arrow(885, 576, 885, 653, "target"); seam_label(897, 610, "S7", "starts a workflow", "HTTP tool", True)
arrow(450, 836, 450, 913, "tight");  seam_label(462, 870, "S9", "model node asks for its client", "IModelGateway, in process")

def rotated(cx, cy, label, color=INK, bg="#FAFAFB"):
    sid, rest = label.split(" ", 1)
    w = tw(label, 12.5) + 18
    add(f'<g transform="translate({cx} {cy}) rotate(-90)">'
        f'<rect x="{-w/2:.1f}" y="-11" width="{w:.1f}" height="22" rx="4" fill="{bg}"/>'
        f'<text x="0" y="4.5" font-size="12.5" fill="{color}" text-anchor="middle">'
        f'<tspan font-weight="700">{sid}</tspan><tspan dx="4">{escape(rest)}</tspan></text></g>')

# seams that skip a layer: S8 in the left gutter, the others in the right gutter
add(f'<path d="M{LX-1} 545 H291 V975 H{LX-3}" fill="none" stroke="{SEAM}" stroke-width="2" marker-end="url(#arr)"/>')
rotated(291, 640, "S8 asks for its models")
add(f'<path d="M981 270 H1035 V715 H983" fill="none" stroke="{SEAM}" stroke-width="2" marker-end="url(#arr)"/>')
add(f'<path d="M981 790 H1115 V195 H983" fill="none" stroke="{SEAM}" stroke-width="2" stroke-dasharray="7 5" marker-end="url(#arr)"/>')
add(f'<path d="M981 300 H1155 V1005 H983" fill="none" stroke="{TARGET}" stroke-width="2" stroke-dasharray="2 4" stroke-linecap="round" marker-end="url(#arrg)"/>')
rotated(1035, 485, "S4 runs its pipelines on  ·  after RAG 1.0")
rotated(1115, 485, "S5 asks for cited evidence  ·  REST")
rotated(1155, 660, "S10 obtains its models  ·  after RAG 1.0", TARGET, "#FFFFFF")

# ---------------------------------------------------------------- suite contract panel
PX, PY, PW, PH = 1185, 135, 215, 960
add(f'<rect x="{PX}" y="{PY}" width="{PW}" height="{PH}" rx="12" fill="#FFFFFF" stroke="#9CA3AF" stroke-width="1.5"/>')
add(f'<path d="M{PX} {PY+44} V{PY+12} a12 12 0 0 1 12 -12 H{PX+PW-12} a12 12 0 0 1 12 12 V{PY+44} Z" fill="#374151"/>')
text(PX + 18, PY + 29, "Suite contract", 17, "#FFFFFF", "700")
text(PX + 18, PY + 68, "Carried across every seam", 12, MUTED, "600")
cy = PY + 84
for title, sub in [("Tenant id", "= workspace id, bound to the"), (None, "authenticated principal"),
                   ("Run id", "one id in every component"),
                   ("Trace context", "W3C traceparent, kept"), (None, "across durable waits"),
                   ("Audit record", "one shape, chained by hash")]:
    if title:
        cy += 12
        add(f'<rect x="{PX+16}" y="{cy}" width="4" height="34" rx="2" fill="#374151"/>')
        text(PX + 28, cy + 13, title, 13.5, INK, "700")
        text(PX + 28, cy + 30, sub, 11.5, MUTED)
        cy += 34
    else:
        text(PX + 28, cy + 12, sub, 11.5, MUTED)
        cy += 16
cy += 26
add(f'<line x1="{PX+16}" y1="{cy}" x2="{PX+PW-16}" y2="{cy}" stroke="#E5E7EB"/>')
cy += 26
text(PX + 18, cy, "The same in every component", 12, MUTED, "600")
cy += 8
for s in ["Telemetry names: prism.*", "Health: /health/live, /ready", "Config: Prism:<Component>:",
          "Problem-details errors", "Outbound guard test vectors", "Schema per component, with RLS",
          "UTC time, time-ordered ids"]:
    cy += 26
    add(f'<circle cx="{PX+22}" cy="{cy-4}" r="3" fill="#6B7280"/>')
    text(PX + 32, cy, s, 12, "#1F2937")
cy = PY + PH - 46
add(f'<rect x="{PX+14}" y="{cy-18}" width="{PW-28}" height="52" rx="8" fill="#F3F4F6"/>')
text(PX + PW/2, cy + 2, "Checked by a conformance kit,", 11.5, MUTED, anchor="middle")
text(PX + PW/2, cy + 20, "not by a shared library", 11.5, MUTED, anchor="middle")

# ---------------------------------------------------------------- people (left column)
actors = [
    (225, "#6D28D9", ["End users,", "assistant builders,", "administrators"], "web client · API · channels"),
    (485, "#1D4ED8", ["Developers of", ".NET applications"], "embed as a library"),
    (745, "#B45309", ["Process developers,", "operators, approvers"], "console · approval queue"),
    (1005, "#0F766E", ["Operators who set", "models, prices", "and quotas"], "console · CLI · settings"),
]
text(30, 150, "PEOPLE AND APPLICATIONS", 11, FAINT, "700", extra='letter-spacing="1.2"')
for my, color, lines, via in actors:
    top = my - 52
    add(f'<rect x="28" y="{top}" width="204" height="104" rx="12" fill="#FFFFFF" stroke="#D1D5DB"/>')
    person(56, top + 34, color)
    for i, s in enumerate(lines):
        text(80, top + 30 + i * 17, s, 13, INK, "600")
    text(46, top + 88, via, 11.5, color, "600")
    add(f'<line x1="233" y1="{my}" x2="{LX-3}" y2="{my}" stroke="{FAINT}" stroke-width="2" marker-end="url(#arra)"/>')

# ---------------------------------------------------------------- foundation
FY = 1150
text(30, FY + 26, "FOUNDATION", 11, FAINT, "700", extra='letter-spacing="1.2"')
text(30, FY + 46, "every component", 12, MUTED)
text(30, FY + 62, "builds on it", 12, MUTED)
blocks = [(".NET 11", None, 130), ("Microsoft Agent Framework", "and Microsoft.Extensions.AI · one version a release", 330),
          ("PostgreSQL", "the one mandatory dependency · one schema per component", 400),
          ("OpenTelemetry", "one export, one set of names", 245)]
bx = SX
for name, sub, w in blocks:
    add(f'<rect x="{bx}" y="{FY}" width="{w}" height="62" rx="10" fill="#F3F4F6" stroke="#D1D5DB"/>')
    if sub:
        text(bx + w/2, FY + 26, name, 14, INK, "700", "middle")
        text(bx + w/2, FY + 45, sub, 11.5, MUTED, anchor="middle")
    else:
        text(bx + w/2, FY + 37, name, 14, INK, "700", "middle")
    add(f'<line x1="{bx + w/2}" y1="{SY+SH+1}" x2="{bx + w/2}" y2="{FY-1}" stroke="#D1D5DB" stroke-width="2"/>')
    bx += w + 16
assert bx - 16 <= SX + SW + 1, bx

text(SX, FY + 88, "Optional, adds capacity only:", 12, MUTED, "600")
ex = chips(SX + 178, FY + 74, ["object storage", "cache", "search store", "message broker"],
           "#D1D5DB", fill="#FFFFFF", color=MUTED, size=11.5, h=22)
text(ex + 28, FY + 88, "Also required: a model endpoint, hosted or local", 12, MUTED, "600")

# ---------------------------------------------------------------- one of each
OY = 1278
text(30, OY + 16, "THE OPERATOR GETS", 11, FAINT, "700", extra='letter-spacing="1.2"')
text(30, OY + 34, "one of each", 12, MUTED)
end = chips(SX, OY, ["one sign-in and tenant", "one run host", "one approval queue", "one model ledger",
                     "one audit trail", "one telemetry pipeline", "one backup", "one release train"],
            "#9CA3AF", fill="#F9FAFB", color="#1F2937", size=12, h=28)
assert end <= W - 20, end

add('</svg>')
open(OUT, "w", encoding="utf-8").write("\n".join(o) + "\n")
print("wrote", OUT)
