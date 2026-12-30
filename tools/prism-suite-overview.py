"""Generates prism-suite-overview.svg, the pictorial view in prism-suite-architecture.md (figure 1).

Run:  python tools/prism-suite-overview.py   (from any folder)
It writes design/architecture/images/prism-suite-overview.svg. Edit the content here
(components, seams, contract) rather than the SVG itself.
"""
import sys
from pathlib import Path
from xml.sax.saxutils import escape

OUT = sys.argv[1] if len(sys.argv) > 1 else str(Path(__file__).resolve().parent.parent / "design" / "architecture" / "images" / "prism-suite-overview.svg")
W, H = 1460, 1335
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
    f'font-family="{FONT}" role="img" aria-label="Prism AI suite: Prism AI Studio on top uses every component; Prism-Agents uses '
    f'Prism AI Workflow and Prism-RAG, which sit side by side; every component reaches models through Prism Gateway; '
    f'numbered seams connect them, a suite contract crosses every seam, and all five stand on .NET, Microsoft Agent Framework, '
    f'PostgreSQL and OpenTelemetry.">')
add('<title>Prism AI suite at a glance</title>')
add('<defs>'
    f'<marker id="arr" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path d="M0 0L10 5L0 10z" fill="{SEAM}"/></marker>'
    f'<marker id="arrg" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path d="M0 0L10 5L0 10z" fill="{TARGET}"/></marker>'
    f'<marker id="arra" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path d="M0 0L10 5L0 10z" fill="{FAINT}"/></marker>'
    '</defs>')
add(f'<rect x="0" y="0" width="{W}" height="{H}" rx="18" fill="#FFFFFF" stroke="#E5E7EB"/>')

text(40, 50, "Prism AI suite at a glance", 24, INK, "700")
text(40, 74, "Five components in four layers. Dependencies point down; tenant, run, trace and audit cross every seam.", 13.5, MUTED)

# legend
lx, ly = 950, 46
arrow(lx, ly, lx + 42, ly, "tight");  text(lx + 52, ly + 4, "tight: in process, same release", 12, MUTED)
arrow(lx, ly + 22, lx + 42, ly + 22, "loose"); text(lx + 52, ly + 26, "loose: HTTP or MCP", 12, MUTED)
arrow(lx + 240, ly + 22, lx + 282, ly + 22, "target"); text(lx + 292, ly + 26, "target: not built yet", 12, MUTED)

# suite boundary
SX, SY, SW, SH = 250, 100, 1180, 1022
add(f'<rect x="{SX}" y="{SY}" width="{SW}" height="{SH}" rx="16" fill="#FAFAFB" stroke="#D1D5DB" stroke-dasharray="6 4"/>')
text(SX + 18, SY + 22, "PRISM AI SUITE", 11, FAINT, "700", extra='letter-spacing="1.2"')
text(SX + SW - 18, SY + 22, "STATE ON 30 DECEMBER 2026  ·  BUILT, NOT RELEASED", 11, FAINT, "700", "end",
     extra='letter-spacing="1.2"')

# ---------------------------------------------------------------- the components
LX, LW, LH = 330, 660, 180
HW = 300                      # width of a half box in the shared layer
RX = LX + LW - HW             # left edge of the right half


def box(x, y, w, h, name, role, color, tint, chip, job, rows, foot, size=12, csize=12, ch=24, gap=32):
    add(f'<rect x="{x}" y="{y}" width="{w}" height="{h}" rx="12" fill="{tint}" stroke="{color}" stroke-width="1.5"/>')
    add(f'<path d="M{x} {y+44} V{y+12} a12 12 0 0 1 12 -12 H{x+w-12} a12 12 0 0 1 12 12 V{y+44} Z" fill="{color}"/>')
    text(x + 20, y + 29, name, 19 if w > 400 else 17, "#FFFFFF", "700")
    text(x + w - 18, y + 28, ("LAYER  ·  " if w > 400 else "") + role, 11, "#FFFFFF", "600", "end",
         extra='letter-spacing="1.2" opacity="0.9"')
    text(x + 20, y + (66 if w > 400 else 63), job, 13.5 if w > 400 else 12.5, "#1F2937", style="italic")
    for i, row in enumerate(rows):
        e = chips(x + 20, y + (78 if w > 400 else 73) + i * gap, row, chip, size=csize, h=ch)
        assert e < x + w - 10, (name, row, e)
    text(x + 20, y + h - 14, foot, 11.5 if w > 400 else 11, MUTED)
    assert tw(foot, 11.5 if w > 400 else 11) * 0.9 < w - 30, (name, foot)
    assert tw(job, 13.5 if w > 400 else 12.5) * 0.93 < w - 30, (name, job)


ST = dict(color="#BE185D", tint="#FDF2F8", chip="#F9A8D4")
AG = dict(color="#1D4ED8", tint="#EFF6FF", chip="#93C5FD")
WF = dict(color="#B45309", tint="#FFFBEB", chip="#FCD34D")
RG = dict(color="#6D28D9", tint="#F5F3FF", chip="#C4B5FD")
GW = dict(color="#0F766E", tint="#F0FDFA", chip="#5EEAD4")

box(LX, 135, LW, LH, "Prism AI Studio", "EXPERIENCE AND COMPOSITION", **ST,
    job="Let people build, publish and operate AI solutions without writing code.",
    rows=[["Visual canvas", "Agents, teams and flows", "Context layers", "Catalogue"],
          ["Apps: chat, API, channels", "Workspaces and identity", "Publication", "One console"]],
    foot="Design, apps and runtime pack  ·  Apache-2.0  ·  built: 96 of 96 work packages done  ·  PrismAI.Studio.*")
box(LX, 395, LW, LH, "Prism-Agents", "AGENTS", **AG,
    job="Decide what an agent may do, and record what it did.",
    rows=[["Limits, budgets, loop control", "Tools and MCP", "Code sandbox", "Guardrails"],
          ["Step journal", "Tenant policy and quotas", "Audit store", "Evaluation kit", "Server and console"]],
    foot="Libraries, server, console  ·  Apache-2.0  ·  built: 65 of 98 work packages done, 33 in review  ·  PrismAI.Agents.*")
box(LX, 655, HW, LH, "Prism AI Workflow", "RUNS", **WF,
    job="Keep work alive across waits and approvals.",
    rows=[["Leases, checkpoints", "Approvals"], ["Event history", "Triggers"], ["PostgreSQL stores", "Console"]],
    foot="1.0.0 built, not released  ·  PrismAI.Workflow.*", csize=11.5, ch=22, gap=27)
box(RX, 655, HW, LH, "Prism-RAG", "CONTEXT  ·  OPTIONAL", **RG,
    job="Know what the content says, and where.",
    rows=[["Connectors, ingestion", "Templates"], ["Retrieval strategies", "Answers"], ["Compiled knowledge", "Memory"]],
    foot="Built as the context layer  ·  PrismAI.RAG.*", csize=11.5, ch=22, gap=27)
box(LX, 915, LW, LH, "Prism Gateway", "MODEL ACCESS", **GW,
    job="Reach any model under one set of rules, and account for every call.",
    rows=[["Providers and connections", "Catalogue and routes", "Retry and fallback", "Rate limits"],
          ["Usage, cost and ledger", "Quotas per tenant", "OpenAI-shaped host", "Console and CLI"]],
    foot="Libraries, optional host, console  ·  Apache-2.0  ·  built: 45 of 62 work packages done, 13 in review  ·  PrismAI.Gateway.*")


def rotated(cx, cy, label, color=INK, bg="#FAFAFB"):
    sid, rest = label.split(" ", 1)
    w = tw(label, 12.5) + 18
    add(f'<g transform="translate({cx} {cy}) rotate(-90)">'
        f'<rect x="{-w/2:.1f}" y="-11" width="{w:.1f}" height="22" rx="4" fill="{bg}"/>'
        f'<text x="0" y="4.5" font-size="12.5" fill="{color}" text-anchor="middle">'
        f'<tspan font-weight="700">{sid}</tspan><tspan dx="4">{escape(rest)}</tspan></text></g>')


def short(x, y, sid, what, how, target=False):
    c = TARGET if target else INK
    add(f'<text x="{x}" y="{y}" font-size="12" fill="{c}"><tspan font-weight="700">{sid}</tspan>'
        f'<tspan dx="5">{escape(what)}</tspan></text>')
    text(x, y + 15, how, 11, TARGET if target else FAINT)

# ---------------------------------------------------------------- seams
# gap 1 (315..395): Studio to Prism-Agents
arrow(450, 316, 450, 393, "tight");  seam_label(462, 350, "S12", "publishes agents to, runs them on", "agent source in process · runs in process or HTTP")
# gap 2 (575..655): Prism-Agents to the two halves
arrow(355, 576, 355, 653, "tight");  short(363, 606, "S1", "durable runs", "run-host port")
arrow(462, 654, 462, 577, "tight");  short(470, 606, "S6", "agent node", "a workflow step")
arrow(566, 576, 566, 653, "target"); short(574, 606, "S7", "HTTP tool", "target", True)
arrow(RX + 22, 576, RX + 22, 653, "loose");  short(RX + 30, 606, "S2", "knowledge", "REST · MCP · in process")
arrow(RX + 170, 576, RX + 170, 653, "target"); short(RX + 178, 606, "S15", "agentic retrieval", "host interfaces", True)
# gap 3 (835..915): the two halves to Prism Gateway
arrow(400, 836, 400, 913, "tight");  short(410, 868, "S9", "model node", "IModelGateway")
arrow(RX + 60, 836, RX + 60, 913, "tight");  short(RX + 70, 868, "S10", "every model", "IModelGateway")
# S5: Prism AI Workflow to Prism-RAG, across the middle gap
MX = (LX + HW + RX) / 2
arrow(LX + HW + 1, 700, RX - 2, 700, "loose")
text(LX + HW + 6, 692, "S5", 12, INK, "700")
# S8: Prism-Agents to Prism Gateway, down the middle gap
add(f'<path d="M{MX} 576 V913" fill="none" stroke="{SEAM}" stroke-width="2" marker-end="url(#arr)"/>')
rotated(MX, 790, "S8 every model")
# S13: Studio to Prism AI Workflow, down the left gutter
add(f'<path d="M{LX-1} 270 H290 V745 H{LX-3}" fill="none" stroke="{SEAM}" stroke-width="2" marker-end="url(#arr)"/>')
rotated(290, 600, "S13 flows, approvals")
# S11 and S14: Studio down a bus on the right, to Prism-RAG and to Prism Gateway
BX = 1030
add(f'<path d="M{LX+LW+1} 250 H{BX} V1005 H{LX+LW+3}" fill="none" stroke="{SEAM}" stroke-width="2" marker-end="url(#arr)"/>')
add(f'<path d="M{BX} 760 H{LX+LW+3}" fill="none" stroke="{SEAM}" stroke-width="2" stroke-dasharray="7 5" marker-end="url(#arr)"/>')
short(BX + 10, 756, "S14", "templates, datasets", "client · optional")
short(BX + 10, 1001, "S11", "settings, catalogue", "usage · playground")
rotated(BX, 480, "S11 to S14  Studio reaches every component")

# ---------------------------------------------------------------- suite contract panel
PX, PY, PW, PH = 1200, 135, 215, 960
add(f'<rect x="{PX}" y="{PY}" width="{PW}" height="{PH}" rx="12" fill="#FFFFFF" stroke="#9CA3AF" stroke-width="1.5"/>')
add(f'<path d="M{PX} {PY+44} V{PY+12} a12 12 0 0 1 12 -12 H{PX+PW-12} a12 12 0 0 1 12 12 V{PY+44} Z" fill="#374151"/>')
text(PX + 18, PY + 29, "Suite contract", 17, "#FFFFFF", "700")
text(PX + 18, PY + 68, "Carried across every seam", 12, MUTED, "600")
cy = PY + 84
for title, sub in [("Tenant id", "= a Studio workspace, bound"), (None, "to the authenticated principal"),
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
for s_ in ["Telemetry names: prism.*", "Health: /health/live, /ready", "Config: Prism:<Component>:",
           "Problem-details errors", "Outbound guard test vectors", "Schema per component, with RLS",
           "UTC time, time-ordered ids"]:
    cy += 26
    add(f'<circle cx="{PX+22}" cy="{cy-4}" r="3" fill="#6B7280"/>')
    text(PX + 32, cy, s_, 12, "#1F2937")
cy = PY + PH - 46
add(f'<rect x="{PX+14}" y="{cy-18}" width="{PW-28}" height="52" rx="8" fill="#F3F4F6"/>')
text(PX + PW/2, cy + 2, "Checked by a conformance kit,", 11.5, MUTED, anchor="middle")
text(PX + PW/2, cy + 20, "not by a shared library", 11.5, MUTED, anchor="middle")

# ---------------------------------------------------------------- people (left column)
actors = [
    (225, ST["color"], ["Builders, end users,", "administrators,", "operators"], "web client · apps · channels"),
    (485, AG["color"], ["Developers of", ".NET applications"], "embed agents, workflows"),
    (790, WF["color"], ["Process developers,", "approvers"], "workflow API · inbox"),
    (1005, GW["color"], ["Operators who set", "models, prices", "and quotas"], "console · CLI · settings"),
]
text(30, 150, "PEOPLE AND APPLICATIONS", 11, FAINT, "700", extra='letter-spacing="1.2"')
for my, color, lines, via in actors:
    top = my - 52
    add(f'<rect x="28" y="{top}" width="196" height="104" rx="12" fill="#FFFFFF" stroke="#D1D5DB"/>')
    person(56, top + 34, color)
    for i, s_ in enumerate(lines):
        text(80, top + 30 + i * 17, s_, 13, INK, "600")
    text(46, top + 88, via, 11.5, color, "600")
    add(f'<line x1="225" y1="{my}" x2="{LX-3}" y2="{my}" stroke="{FAINT}" stroke-width="2" marker-end="url(#arra)"/>')

# ---------------------------------------------------------------- foundation
FY = 1150
text(30, FY + 26, "FOUNDATION", 11, FAINT, "700", extra='letter-spacing="1.2"')
text(30, FY + 46, "every component", 12, MUTED)
text(30, FY + 62, "builds on it", 12, MUTED)
blocks = [(".NET 11", None, 130), ("Microsoft Agent Framework", "and Microsoft.Extensions.AI · one version a release", 340),
          ("PostgreSQL", "the one mandatory dependency · one schema per component", 410),
          ("OpenTelemetry", "one export, one set of names", 252)]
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
end = chips(SX, OY, ["one sign-in and tenant", "one console", "one run host", "one approval queue", "one model ledger",
                     "one audit trail", "one telemetry pipeline", "one backup"],
            "#9CA3AF", fill="#F9FAFB", color="#1F2937", size=12, h=28)
assert end <= W - 20, end

add('</svg>')
open(OUT, "w", encoding="utf-8").write("\n".join(o) + "\n")
print("wrote", OUT)
