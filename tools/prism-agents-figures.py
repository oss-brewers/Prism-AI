"""Generates the figures of the Prism-Agents architecture and design documents, in the style of the suite figures.

Run:  python tools/prism-agents-figures.py            (from any folder; writes every figure)
      python tools/prism-agents-figures.py context    (only the figures whose name contains the word)

Writes into design/Prism-Agents/architecture/images (the figures of architecture/prism-agents-architecture.md) and
design/Prism-Agents/design/images (the figures of the design documents). Edit the content here rather than the SVG files.
"""
import sys
from pathlib import Path
from xml.sax.saxutils import escape

ROOT = Path(__file__).resolve().parent.parent / "design" / "Prism-Agents"
ARCH = ROOT / "architecture" / "images"
DESIGN = ROOT / "design" / "images"

FONT = "Segoe UI, -apple-system, Helvetica, Arial, sans-serif"
INK, MUTED, FAINT, LINE = "#111827", "#4B5563", "#6B7280", "#D1D5DB"
SEAM = "#374151"
RAG = dict(name="Prism-RAG", color="#6D28D9", tint="#F5F3FF")
AG = dict(name="Prism-Agents", color="#1D4ED8", tint="#EFF6FF")
WF = dict(name="Prism AI Workflow", color="#B45309", tint="#FFFBEB")
MAF = dict(name="Microsoft Agent Framework", color="#4B5563", tint="#F3F4F6")
GW = dict(name="Prism Gateway", color="#0F766E", tint="#F0FDFA")
EXT = dict(name="", color="#6B7280", tint="#FFFFFF")
GUARD = dict(name="", color="#B91C1C", tint="#FEF2F2")
OK = dict(name="", color="#047857", tint="#ECFDF5")
GW_ARROW = ("arrt", GW["color"])      # the arrow marker in Prism Gateway's colour, for the figures that ask for it


def tw(s, size=12.0):
    """Rough width of a string in a sans-serif face."""
    narrow = sum(1 for c in s if c in "ilI.,:;'|· ()[]!jtfr-")
    wide = sum(1 for c in s if c in "MWmw@")
    caps = sum(1 for c in s if c.isupper() and c not in "MWI")
    rest = len(s) - narrow - wide - caps
    return size * (0.545 * rest + 0.31 * narrow + 0.84 * wide + 0.66 * caps)


def wrap(s, width, size=12.0):
    """Greedy word wrap to a pixel width."""
    out, cur = [], ""
    for word in s.split():
        trial = (cur + " " + word).strip()
        if cur and tw(trial, size) > width:
            out.append(cur)
            cur = word
        else:
            cur = trial
    if cur:
        out.append(cur)
    return out


class Svg:
    def __init__(self, w, h, label, title=None, markers=()):
        """markers: further (id, colour) arrow markers, beside the standard ones, for this figure alone."""
        self.w, self.h, self.o = w, h, []
        self.add(f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {w} {h}" width="{w}" height="{h}" '
                 f'font-family="{FONT}" role="img" aria-label="{escape(label)}">')
        if title:
            self.add(f"<title>{escape(title)}</title>")
        markers = (("arr", SEAM), ("arrf", FAINT), ("arrb", AG["color"]), ("arrw", WF["color"]),
                   ("arrp", RAG["color"]), ("arrr", GUARD["color"]), ("arrg", OK["color"])) + tuple(markers)
        self.add("<defs>" + "".join(
            f'<marker id="{i}" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" '
            f'orient="auto-start-reverse"><path d="M0 0L10 5L0 10z" fill="{c}"/></marker>' for i, c in markers) + "</defs>")
        self.add(f'<rect x="0" y="0" width="{w}" height="{h}" rx="18" fill="#FFFFFF" stroke="#E5E7EB"/>')

    # ------------------------------------------------------------ primitives
    def add(self, s):
        self.o.append(s)

    def text(self, x, y, s, size=12, fill=INK, weight="normal", anchor="start", style="", bg=None, mono=False):
        if bg:
            w = tw(s, size) + 10
            x0 = x - w / 2 if anchor == "middle" else (x - w + 5 if anchor == "end" else x - 5)
            self.add(f'<rect x="{x0:.1f}" y="{y - size:.1f}" width="{w:.1f}" height="{size + 6:.1f}" rx="3" fill="{bg}"/>')
        st = f' font-style="{style}"' if style else ""
        fam = ' font-family="Cascadia Mono, Consolas, Menlo, monospace"' if mono else ""
        self.add(f'<text x="{x:.1f}" y="{y:.1f}" font-size="{size}" fill="{fill}" font-weight="{weight}" '
                 f'text-anchor="{anchor}"{st}{fam}>{escape(s)}</text>')

    def lines(self, x, y, rows, size=12, fill=MUTED, leading=None, weight="normal", anchor="start", mono=False):
        """Several lines of text; returns the baseline after the last one."""
        leading = leading or size * 1.4
        for i, row in enumerate(rows):
            self.text(x, y + i * leading, row, size, fill, weight, anchor, mono=mono)
        return y + len(rows) * leading

    def para(self, x, y, s, width, size=12, fill=MUTED, leading=None, weight="normal"):
        return self.lines(x, y, wrap(s, width, size), size, fill, leading, weight)

    def caps(self, x, y, s, fill=FAINT, size=11, anchor="start"):
        self.add(f'<text x="{x:.1f}" y="{y:.1f}" font-size="{size}" fill="{fill}" font-weight="700" '
                 f'letter-spacing="1.3" text-anchor="{anchor}">{escape(s.upper())}</text>')

    def title(self, t, sub):
        self.text(36, 46, t, 22, INK, "700")
        self.text(36, 70, sub, 13.5, MUTED)

    def rect(self, x, y, w, h, fill="#FFFFFF", stroke=SEAM, rx=10, sw=1.5, dash=None, opacity=None):
        d = f' stroke-dasharray="{dash}"' if dash else ""
        op = f' opacity="{opacity}"' if opacity else ""
        st = f' stroke="{stroke}" stroke-width="{sw}"' if stroke else ""
        self.add(f'<rect x="{x:.1f}" y="{y:.1f}" width="{w:.1f}" height="{h:.1f}" rx="{rx}" fill="{fill}"{st}{d}{op}/>')

    def box(self, x, y, w, h, p, dash=None, rx=10):
        self.rect(x, y, w, h, p["tint"], p["color"], rx, 1.5, dash)

    def head(self, x, y, w, h, p, name, tag=None, size=16, band=40):
        """A product box with a solid header band; returns the y of the body."""
        self.rect(x, y, w, h, p["tint"], p["color"], 12, 1.5)
        self.add(f'<path d="M{x} {y + band} V{y + 12} a12 12 0 0 1 12 -12 H{x + w - 12} a12 12 0 0 1 12 12 V{y + band} Z" '
                 f'fill="{p["color"]}"/>')
        self.text(x + 18, y + band / 2 + size * 0.36, name, size, "#FFFFFF", "700")
        if tag:
            self.caps(x + w - 18, y + band / 2 + 4, tag, "#FFFFFF", 10.5, "end")
        return y + band

    def card(self, x, y, w, h, title, rows=(), p=EXT, tsize=13.5, rsize=11.5, dash=None, tcolor=None, center=False):
        """A plain box with a bold title and muted lines beneath."""
        self.rect(x, y, w, h, p["tint"], p["color"], 10, 1.5, dash)
        tc = tcolor or (p["color"] if p not in (EXT, MAF) else INK)
        if center:
            total = tsize + len(rows) * rsize * 1.4
            ty = y + (h - total) / 2 + tsize * 0.85
            self.text(x + w / 2, ty, title, tsize, tc, "700", "middle")
            self.lines(x + w / 2, ty + rsize * 1.55, rows, rsize, MUTED, anchor="middle")
        else:
            self.text(x + 14, y + 12 + tsize * 0.85, title, tsize, tc, "700")
            self.lines(x + 14, y + 12 + tsize * 0.85 + rsize * 1.6, rows, rsize, MUTED)

    def pill(self, x, y, s, stroke=LINE, fill="#FFFFFF", color=INK, size=12, h=24, mono=False, w=None):
        """w: a width to use in place of the estimate, where two pills must share a tight row."""
        w = w or ((len(s) * size * 0.61 + 22) if mono else tw(s, size) + 22)
        self.rect(x, y, w, h, fill, stroke, h / 2, 1)
        self.text(x + w / 2, y + h / 2 + size * 0.36, s, size, color, anchor="middle", mono=mono)
        return w

    def pills(self, x, y, width, items, stroke=LINE, fill="#FFFFFF", color=INK, size=12, h=24, gap=8, vgap=8, mono=False):
        """Flow layout of pills inside a width; returns the y below the last row."""
        cx, cy = x, y
        for s in items:
            w = (len(s) * size * 0.61 + 22) if mono else tw(s, size) + 22
            if cx > x and cx + w > x + width:
                cx, cy = x, cy + h + vgap
            self.pill(cx, cy, s, stroke, fill, color, size, h, mono)
            cx += w + gap
        return cy + h

    def line(self, x1, y1, x2, y2, dashed=False, color=SEAM, marker="arr", width=2, dash="7 5"):
        d = f' stroke-dasharray="{dash}"' if dashed else ""
        m = f' marker-end="url(#{marker})"' if marker else ""
        self.add(f'<line x1="{x1:.1f}" y1="{y1:.1f}" x2="{x2:.1f}" y2="{y2:.1f}" stroke="{color}" '
                 f'stroke-width="{width}"{d}{m}/>')

    def path(self, pts, dashed=False, color=SEAM, marker="arr", width=2, dash="7 5", start=None):
        """A polyline through points, with square corners."""
        d = "M" + " L".join(f"{x:.1f} {y:.1f}" for x, y in pts)
        ds = f' stroke-dasharray="{dash}"' if dashed else ""
        m = f' marker-end="url(#{marker})"' if marker else ""
        ms = f' marker-start="url(#{start})"' if start else ""
        self.add(f'<path d="{d}" fill="none" stroke="{color}" stroke-width="{width}" stroke-linejoin="round"{ds}{m}{ms}/>')

    def label(self, x, y, s, size=11.5, fill=MUTED, anchor="middle", bg="#FFFFFF", weight="normal"):
        self.text(x, y, s, size, fill, weight, anchor, bg=bg)

    def num(self, cx, cy, n, color=SEAM, r=10):
        self.add(f'<circle cx="{cx:.1f}" cy="{cy:.1f}" r="{r}" fill="{color}"/>')
        self.text(cx, cy + 4, str(n), 11, "#FFFFFF", "700", "middle")

    def person(self, cx, cy, color=SEAM):
        self.add(f'<circle cx="{cx}" cy="{cy - 6}" r="6" fill="none" stroke="{color}" stroke-width="2"/>')
        self.add(f'<path d="M{cx - 10} {cy + 12} q0 -10 10 -10 q10 0 10 10" fill="none" stroke="{color}" stroke-width="2"/>')

    def cyl(self, cx, top, w, h, name, sub=None, fill="#F3F4F6", stroke=SEAM, size=15, ny=50):
        """ny: the baseline of the name below the top, for a cylinder that holds more than its name."""
        l = cx - w / 2
        self.add(f'<path d="M{l} {top + 14} V{top + h} a{w / 2} 14 0 0 0 {w} 0 V{top + 14}" fill="{fill}" stroke="{stroke}" stroke-width="1.5"/>')
        self.add(f'<ellipse cx="{cx}" cy="{top + 14}" rx="{w / 2}" ry="14" fill="#E5E7EB" stroke="{stroke}" stroke-width="1.5"/>')
        self.text(cx, top + ny, name, size, INK, "700", "middle")
        if sub:
            self.text(cx, top + 68, sub, 11.5, MUTED, anchor="middle")

    def swatch(self, x, y, p, name, size=12):
        self.rect(x, y - 12, 16, 16, p["tint"], p["color"], 4, 1.5)
        self.text(x + 24, y, name, size, INK)
        return x + 24 + tw(name, size) + 26

    def save(self, folder, name):
        self.add("</svg>")
        folder.mkdir(parents=True, exist_ok=True)
        path = folder / name
        open(path, "w", encoding="utf-8", newline="\n").write("\n".join(self.o) + "\n")
        print("wrote", path)


# ---------------------------------------------------------------- sequence diagrams
def sequence(folder, name, label, title, sub, lanes, steps, lane_w=200, left=118, notes=(), bands=(), footer=None, width=None):
    """Draws a sequence diagram.

    lanes:  [(name, palette, is_person)]
    steps:  [(from, to, text, is_reply)] with lane indexes; from == to draws a self call. A step may carry a fifth
            item, the gap in pixels before the next step.
    bands:  [(after_step, text, fill, ink)] a shaded band in the gap after a step; give that step a wide gap.
    notes:  [(step, lane, text)] small notes to the right of a lifeline at a step.
    """
    X = [left + i * lane_w for i in range(len(lanes))]
    Y, y = [], 172
    for st in steps:
        Y.append(y)
        gap = st[4] if len(st) > 4 else (56 if st[0] == st[1] else 44)
        y += gap
    H = Y[-1] + (104 if footer else 70)
    W = width or (X[-1] + left)
    s = Svg(W, H, label, title)
    s.title(title, sub)
    for after, text, fill, ink in bands:
        b0, b1 = Y[after - 1] + 18, Y[after] - 30
        s.rect(26, b0, W - 52, b1 - b0, fill, None, 10)
        s.text(W / 2, (b0 + b1) / 2 + 4, text, 12.5, ink, "600", "middle")
    for (lname, p, actor), x in zip(lanes, X):
        s.line(x, 128, x, H - (70 if footer else 36), dashed=True, color=LINE, marker=None, width=1.5)
        hw = min(lane_w - 20, 176)
        if p in (EXT, MAF):
            s.rect(x - hw / 2, 92, hw, 40, "#FFFFFF", "#9CA3AF", 10, 1.2)
            if actor:
                s.person(x - hw / 2 + 26, 112, SEAM)
                s.text(x + 12, 117, lname, 13, INK, "600", "middle")
            else:
                s.text(x, 117, lname, 13, INK, "600", "middle")
        else:
            s.rect(x - hw / 2, 92, hw, 40, p["color"], None, 10)
            s.text(x, 117, lname, 13, "#FFFFFF", "700", "middle")
    for n, st in enumerate(steps, 1):
        a, b, text, reply = st[:4]
        y = Y[n - 1]
        lw = tw(text, 12.3)
        if a == b:
            x = X[a] + 4
            s.add(f'<path d="M{x} {y} h44 v22 h-42" fill="none" stroke="{SEAM}" stroke-width="2" marker-end="url(#arr)"/>')
            gx, ty = x + 58, y + 15
        else:
            d = 1 if b > a else -1
            x1, x2 = X[a] + d * 3, X[b] - d * 4
            s.line(x1, y, x2, y, dashed=reply)
            gx, ty = (x1 + x2) / 2 - (lw + 26) / 2, y - 10
        s.text(gx + 26, ty, text, 12.3, INK, bg="#FFFFFF")
        s.num(gx + 10, ty - 4.5, n)
    for step, lane, text in notes:
        s.text(X[lane] + 12, Y[step - 1] + 18, text, 11.3, MUTED, style="italic", bg="#FFFFFF")
    if footer:
        fy = H - 34
        s.line(36, fy - 4, 76, fy - 4)
        s.text(84, fy, "call", 12, MUTED)
        s.line(126, fy - 4, 166, fy - 4, dashed=True)
        s.text(174, fy, "reply", 12, MUTED)
        s.text(W - 36, fy, footer, 12, INK, "600", "end")
    s.save(folder, name)


# ================================================================ architecture figures

# ---------------------------------------------------------------- figure 1: system context
def context():
    s = Svg(1340, 864, "System context of Prism-Agents: a set of libraries embedded in a host application, on Microsoft "
            "Agent Framework, with Prism Gateway embedded for model access and Prism AI Workflow embedded for durable runs; "
            "it reaches model providers through Prism Gateway, and tools and MCP servers, Prism-RAG, sandbox executors, "
            "PostgreSQL and an optional telemetry backend.",
            "Prism-Agents: system context")
    s.title("Prism-Agents in its setting",
            "A set of libraries inside a host application. The host authenticates; Prism-Agents decides what an agent may do, and records it.")

    # people
    s.caps(36, 118, "People")
    people = [("Agent developer", "defines agents and tools,", "tests and debugs runs"),
              ("Operator", "deploys, scales, monitors,", "caps cost"),
              ("Tenant administrator", "sets models, tools, limits,", "policy; reads the audit"),
              ("Security reviewer", "sees what an agent may do,", "audits what it did"),
              ("End user, approver", "asks through the host;", "approves or answers")]
    py = 132
    for name, a, b in people:
        s.rect(36, py, 214, 78, "#FFFFFF", "#9CA3AF", 10, 1.2)
        s.person(62, py + 34)
        s.text(86, py + 28, name, 13, INK, "700")
        s.lines(86, py + 46, [a, b], 11.3, MUTED, 15)
        py += 92

    # host application
    hx, hy, hw, hh = 300, 104, 590, 514
    s.rect(hx, hy, hw, hh, "#FAFAFB", "#9CA3AF", 14, 1.5, "7 5")
    s.caps(hx + 20, hy + 26, "Host application · .NET generic host")
    s.card(hx + 20, hy + 40, hw - 40, 90, "Application code", [], EXT)
    s.text(hx + 34, hy + 84, "Endpoints or a user interface. It authenticates callers, and supplies:", 11.8, MUTED)
    s.pills(hx + 34, hy + 96, hw - 60, ["tenant resolver", "permission check", "secret provider", "key provider", "event handlers"],
            "#9CA3AF", size=11.3, h=22, gap=6)

    by = s.head(hx + 20, hy + 148, hw - 40, 236, AG, "Prism-Agents", "the agent layer")
    s.text(hx + 38, by + 26, "Decide what an agent may do, and record what it did.", 13, INK, style="italic")
    yb = s.pills(hx + 38, by + 40, hw - 76,
                 ["Agent definitions", "Run engine", "Limits and budgets", "Model access", "Tools and MCP", "Guardrails",
                  "Approval policy", "Tenant policy and quotas", "Audit record", "Code sandbox port", "Run-host port",
                  "Stores", "Testing and evaluation"], AG["color"], size=12)
    s.text(hx + 38, yb + 22, "Libraries, Apache-2.0. An agent built here is a Microsoft Agent Framework agent.", 11.5, MUTED)

    # what Prism-Agents stands on, inside the host: three boxes that share the width of the box above
    ry = hy + 404
    beneath = [(WF, 184, "Prism AI Workflow", ["embedded as a library, optional", "durable runs, approvals,", "event history"]),
               (GW, 146, "Prism Gateway", ["model access: providers,", "retry and fallback,", "usage and cost"]),
               (MAF, 204, "Microsoft Agent Framework", ["and Microsoft.Extensions.AI", "agent loop, tools, workflows,", "telemetry"])]
    bx = hx + 20
    for p, bw, name, rows in beneath:
        s.card(bx, ry, bw, 90, name, rows, p)
        s.line(bx + bw / 2, hy + 384, bx + bw / 2, ry - 3)
        bx += bw + 8

    # PostgreSQL, below the host
    cx = hx + hw / 2
    pg = hy + hh + 40
    s.cyl(cx, pg, 420, 78, "PostgreSQL", "the only service a durable deployment needs besides a model provider")
    s.line(cx, hy + hh + 2, cx, pg - 3)
    s.label(cx + 30, hy + hh + 26, "SQL", 11.3, anchor="start")

    # externals: the column is narrow enough to leave the arrows room for a label of two lines
    ex, ew = 1028, 276
    s.caps(ex, 118, "Reached through ports")
    ext = [
        (EXT, "Model providers", ["Anthropic · OpenAI · Ollama for local models", "each a provider package of Prism Gateway"],
         ["model calls,", "through Prism Gateway"], False),
        (EXT, "Tool APIs and MCP servers", ["stdio and streamable HTTP", "every destination passes the outbound guard"], ["tool calls"], False),
        (RAG, "Prism-RAG", ["REST API with its .NET client, and MCP server", "passages with sources, and memory"], ["knowledge"], True),
        (EXT, "Sandbox", ["a container engine on this host, or", "remote executors on separate machines"], ["code"], False),
        (EXT, "Telemetry backend", ["optional: OpenTelemetry exporter that the", "operator configures; nothing is sent otherwise"], ["OTLP"], True),
    ]
    ey = 132
    anchors = []
    for p, name, rows, lab, loose in ext:
        dash = "6 4" if name == "Telemetry backend" else None
        s.card(ex, ey, ew, 78, name, rows, p, dash=dash)
        anchors.append((ey + 39, lab, loose, name))
        ey += 92
    for y, lab, loose, name in anchors:
        col = FAINT if name == "Telemetry backend" else SEAM
        s.line(hx + hw + 2, y, ex - 4, y, dashed=loose, color=col, marker="arrf" if name == "Telemetry backend" else "arr")
        for i, part in enumerate(reversed(lab)):        # the last line sits on the arrow, the others above it
            s.label((hx + hw + ex) / 2, y - 7 - i * 14, part, 11.3, bg=None)

    # people arrows
    for i in range(5):
        y = 132 + i * 92 + 39
        s.line(252, y, hx - 4, y, color=SEAM)

    # footer
    fy = 800
    s.line(36, fy - 4, 76, fy - 4)
    s.text(84, fy, "in process, or the service's own protocol", 12, MUTED)
    s.line(330, fy - 4, 370, fy - 4, dashed=True)
    s.text(378, fy, "loose: HTTP or MCP, independent versions", 12, MUTED)
    x = s.swatch(660, fy, AG, "Prism-Agents")
    x = s.swatch(x, fy, WF, "Prism AI Workflow")
    x = s.swatch(x, fy, RAG, "Prism-RAG")
    x = s.swatch(x, fy, GW, "Prism Gateway")
    s.swatch(x, fy, MAF, "Microsoft")
    s.text(36, fy + 34, "The core packages depend on Microsoft Agent Framework, Microsoft.Extensions.AI and Prism Gateway's core. "
           "Everything else arrives through a separate package: every box on the right, and Prism AI Workflow.", 12, MUTED)
    s.save(ARCH, "prism-agents-context.svg")


# ---------------------------------------------------------------- figure 2: layers
def layers():
    W, H = 1340, 1096
    s = Svg(W, H, "Layers of Prism-Agents: entry points on top; the core with its run pipeline, model access and tool "
            "pipeline and the services they share; Prism Gateway beneath the model access, with providers and connections, "
            "retry and fallback, rate limits, usage and cost, and tenant credentials and quotas; Microsoft Agent Framework "
            "and Microsoft.Extensions.AI beneath, which run the agent loop; and at the bottom the ports, each with the "
            "adapters that ship in separate packages, where Prism Gateway stands in the place of a model port.",
            "Prism-Agents: layers")
    s.title("Layers: what Prism-Agents adds, what the framework runs, what plugs in",
            "Prism-Agents is middleware around Microsoft Agent Framework's agent loop, and a set of ports. It builds no loop and no graph engine of its own.")
    L, R = 36, W - 36
    IW = R - L

    # ---- entry points
    s.caps(L, 112, "Entry points")
    eps = [("IAgentRunner", ["start, stream and cancel a run;", "the API a host application calls"]),
           ("PrismAgent : AIAgent", ["the same agent as a framework agent:", "in a workflow, as a tool, behind hosting"]),
           ("Management services", ["runs, approvals, tenants, settings,", "audit export; each needs a permission"]),
           ("Server package · CLI", ["optional: runs over HTTP with streaming;", "migrate, run and trace from a terminal"])]
    ew = (IW - 3 * 16) / 4
    for i, (name, rows) in enumerate(eps):
        s.card(L + i * (ew + 16), 124, ew, 76, name, rows, EXT, tsize=13)

    # ---- core
    cy = 224
    ch = 360
    by = s.head(L, cy, IW, ch, AG, "Prism-Agents core", "Prism.Agents · Prism.Agents.Abstractions")
    cols = [
        ("Run pipeline", "around one run, and the tree of agents it starts",
         ["tenant and admission", "idempotent start", "limits and budgets", "input guardrails", "step sequencing",
          "loop detection", "output schema and repair", "output guardrails", "run events and result"]),
        ("Model access", "around every model call, above Prism Gateway",
         ["step journal: replay or record", "context strategy", "run budget: reserve and settle", "capability check at build",
          "fallback list of the agent", "usage and cost of the step"]),
        ("Tool pipeline", "around every tool call, as function middleware",
         ["allow-list and policy", "approval decision", "tool-call guardrails", "argument validation",
          "timeout and retry", "outbound guard", "result limits", "result record", "audit record"]),
    ]
    cw = (IW - 40 - 2 * 16) / 3
    for i, (name, sub, items) in enumerate(cols):
        x = L + 20 + i * (cw + 16)
        s.rect(x, by + 16, cw, 168, "#FFFFFF", AG["color"], 10, 1.2)
        s.text(x + 14, by + 40, name, 14, AG["color"], "700")
        s.text(x + 14, by + 58, sub, 11.3, MUTED)
        s.pills(x + 14, by + 70, cw - 24, items, "#BFDBFE", "#F8FAFF", INK, 11.3, 22, 6, 6)
    sy = by + 198
    s.rect(L + 20, sy, IW - 40, 100, "#FFFFFF", AG["color"], 10, 1.2)
    s.text(L + 34, sy + 24, "Shared services", 14, AG["color"], "700")
    s.text(L + 150, sy + 24, "every pipeline reads the same run context: tenant, user, run, session, step, budget, cancellation", 11.3, MUTED)
    s.pills(L + 34, sy + 36, IW - 68,
            ["Tenant settings and quotas", "Agent catalogue and versions", "Audit chain", "Secrets cache", "Content encryption",
             "Lifecycle events", "Errors with stable codes", "Health checks", "Telemetry: traces, metrics, logs"],
            "#BFDBFE", "#F8FAFF", INK, 11.3, 22, 6, 6)

    # ---- Prism Gateway, beneath the model access. The band is narrower than the core, so that the arrows of the
    #      other two columns pass it on their way to the framework.
    xs = [L + 20 + i * (cw + 16) + cw / 2 for i in range(3)]
    gy, GH, gwid = cy + ch + 30, 66, 720
    gx = xs[1] - gwid / 2
    s.rect(gx, gy, gwid, GH, GW["tint"], GW["color"], 12, 1.5)
    s.text(gx + 18, gy + 25, "Prism Gateway", 14, GW["color"], "700")
    s.text(gx + 132, gy + 25, "a component of its own, used by every Prism product", 11.3, MUTED)
    s.pills(gx + 18, gy + 34, gwid - 36,
            ["providers and connections", "retry and fallback", "rate limits", "usage, prices and cost", "tenant credentials and quotas"],
            "#5EEAD4", "#FFFFFF", INK, 11.3, 22, 6, 6)

    # ---- framework
    fy = gy + GH + 30
    FH = 122
    s.rect(L, fy, IW, FH, MAF["tint"], MAF["color"], 12, 1.5)
    s.text(L + 18, fy + 28, "Microsoft Agent Framework and Microsoft.Extensions.AI", 15, INK, "700")
    s.text(L + 18, fy + 47, "run the loop: call the model, invoke the tools it asks for, return the results, repeat", 11.8, MUTED)
    s.pills(L + 18, fy + 58, IW - 36,
            ["ChatClientAgent", "FunctionInvokingChatClient", "IChatClient", "AIFunction", "AIContextProvider",
             "ChatHistoryProvider", "compaction", "Workflow · Executor · RequestPort", "agent as a tool", "OpenTelemetry instrumentation"],
            "#9CA3AF", "#FFFFFF", INK, 11.3, 22, 6, 6, mono=False)
    s.line(xs[0], cy + ch + 2, xs[0], fy - 3)
    s.line(xs[2], cy + ch + 2, xs[2], fy - 3)
    s.line(xs[1], cy + ch + 2, xs[1], gy - 3)
    s.line(xs[1], gy + GH + 2, xs[1], fy - 3)
    s.label(xs[0] + 12, cy + ch + 19, "wraps", 11.3, anchor="start")
    s.label(xs[1] + 12, cy + ch + 19, "asks for a client, and wraps it", 11.3, anchor="start")
    s.label(xs[1] + 12, gy + GH + 19, "builds on Microsoft.Extensions.AI", 11.3, anchor="start")

    # ---- ports
    py = fy + FH + 44
    s.caps(L, py - 10, "Ports, and the adapters that ship in separate packages")
    ports = [
        ("Prism Gateway", False, "models", ["Anthropic", "OpenAI", "Ollama", "scripted fake"], GW),
        ("Store interfaces", False, "what only Prism-Agents holds", ["in memory", "PostgreSQL"], EXT),
        ("IRunHost", True, "keeps a run alive", ["in process", "Prism AI Workflow"], WF),
        ("ISandboxProvider", True, "runs untrusted code", ["container", "remote executor"], EXT),
        ("AIContextProvider", True, "knowledge and memory", ["Prism-RAG", "any provider"], RAG),
        ("AIFunction", True, "tools", [".NET methods", "MCP servers"], EXT),
        ("Host interfaces", False, "supplied by the host", ["tenant resolver", "permissions", "secrets", "keys"], EXT),
    ]
    pw = (IW - 6 * 12) / 7
    for i, (name, mono, sub, adapters, p) in enumerate(ports):
        x = L + i * (pw + 12)
        s.rect(x, py, pw, 150, "#FFFFFF", SEAM if p is EXT else p["color"], 10, 1.5)
        s.text(x + 12, py + 24, name, 12.3 if mono else 13, INK if p is EXT else p["color"], "700", mono=mono)
        s.text(x + 12, py + 42, sub, 11.2, MUTED)
        yy = py + 54
        for a in adapters:
            col = p if (p is GW or (p is not EXT and a in ("Prism AI Workflow", "Prism-RAG"))) else None
            s.pill(x + 12, yy, a, col["color"] if col else LINE, col["tint"] if col else "#F9FAFB", INK, 11.3, 21)
            yy += 23

    fy2 = H - 28
    s.text(L, fy2, "Dependencies point down. The core references the framework and Prism Gateway's core, and no adapter; only the "
           "host's composition root names an adapter or a provider package.", 12, MUTED)
    s.save(ARCH, "prism-agents-layers.svg")


# ---------------------------------------------------------------- figure: deployment shapes
def deployment():
    W, H = 1340, 812
    s = Svg(W, H, "Three deployment shapes of Prism-Agents: embedded in one process with in-memory stores; a durable "
            "service of several instances on PostgreSQL with Prism AI Workflow and a container sandbox; and a scaled shape "
            "with run workers, a highly available PostgreSQL and a pool of remote sandbox executors.",
            "Prism-Agents: deployment shapes")
    s.title("Deployment shapes", "The same agent code in all three. The step from one shape to the next is a change of packages and configuration.")
    L = 36
    cw, gap, ch = 410, 19, 610
    cols = [L + i * (cw + gap) for i in range(3)]
    heads = [("1", "Embedded", "development, tests, short interactive runs"),
             ("2", "Durable service", "most production use"),
             ("3", "Scaled, code off the host", "many tenants, untrusted code kept away from data")]
    for x, (n, name, sub) in zip(cols, heads):
        s.rect(x, 100, cw, ch, "#FAFAFB", "#D1D5DB", 14, 1.2)
        s.num(x + 28, 130, n, AG["color"], 13)
        s.text(x + 50, 135, name, 16, INK, "700")
        s.text(x + 22, 160, sub, 12, MUTED)

    def proc(x, y, w, h, name, count, pills):
        s.rect(x, y, w, h, "#FFFFFF", SEAM, 10, 1.5)
        s.text(x + 14, y + 24, name, 13, INK, "700")
        if count:
            s.text(x + w - 14, y + 24, count, 11.5, MUTED, anchor="end")
        yy = y + 36
        for label, p in pills:
            s.pill(x + 14, yy, label, p["color"] if p is not EXT else LINE, p["tint"] if p is not EXT else "#F9FAFB", INK, 11.5, 22)
            yy += 26

    def packages(x, rows):
        s.text(x + 22, 612, "Packages", 12, INK, "700")
        s.lines(x + 22, 632, rows, 11, MUTED, 16, mono=True)

    # ---- 1 embedded
    x = cols[0]
    proc(x + 22, 182, cw - 44, 152, "Host process", "one",
         [("your application", EXT), ("Prism-Agents core", AG), ("in-process run host", AG), ("in-memory stores", AG)])
    s.rect(x + 22, 380, cw - 44, 50, "#FFFFFF", SEAM, 10, 1.5)
    s.text(x + cw / 2, 410, "Model provider, or the scripted fake", 12.5, INK, "600", "middle")
    s.line(x + cw / 2, 336, x + cw / 2, 377)
    s.para(x + 22, 476, "No service besides a model provider. Nothing is durable: a run does not survive a restart, and an approval "
           "waits in memory until the caller answers it.", cw - 44, 12, MUTED, 17)
    packages(x, ["PrismAI.Agents", "PrismAI.Gateway.Providers.Anthropic, .OpenAI or .Ollama", "PrismAI.Agents.Testing (the fake)"])

    # ---- 2 durable
    x = cols[1]
    proc(x + 22, 182, cw - 44, 152, "Host process", "two or more",
         [("your application", EXT), ("Prism-Agents core and PostgreSQL stores", AG), ("Prism AI Workflow run host", WF), ("container sandbox provider", AG)])
    s.cyl(x + 125, 368, 206, 110, "PostgreSQL", None, size=14)
    s.pill(x + 68, 428, "prism_agents", AG["color"], "#FFFFFF", AG["color"], 11, 20, mono=True)
    s.pill(x + 61, 452, "prism_workflow", WF["color"], "#FFFFFF", WF["color"], 11, 20, mono=True)
    s.rect(x + 246, 382, cw - 268, 96, "#FFFFFF", SEAM, 10, 1.5)
    s.lines(x + 258, 408, ["Container engine"], 12.5, INK, weight="700")
    s.lines(x + 258, 428, ["gVisor or Kata", "Containers runtime"], 11.3, MUTED, 15)
    s.line(x + 125, 336, x + 125, 366)
    s.line(x + 317, 336, x + 317, 379)
    s.rect(x + 22, 506, cw - 44, 38, "#FFFFFF", SEAM, 10, 1.5)
    s.text(x + cw / 2, 530, "Model provider", 12.5, INK, "600", "middle")
    s.para(x + 22, 566, "Any instance resumes any run. One backup of the database covers every table.", cw - 44, 12, MUTED, 17)
    packages(x, ["+ PrismAI.Agents.Stores.PostgreSql", "+ PrismAI.Agents.PrismWorkflow", "+ PrismAI.Agents.Sandbox.Container",
                 "+ PrismAI.Gateway.Stores.PostgreSql, for one ledger"])

    # ---- 3 scaled
    x = cols[2]
    hwid = (cw - 44 - 12) / 2
    proc(x + 22, 182, hwid, 126, "API instances", "n",
         [("your endpoints", EXT), ("Prism-Agents", AG), ("starts and streams", EXT)])
    proc(x + 34 + hwid, 182, hwid, 126, "Run workers", "n",
         [("Prism-Agents", AG), ("Prism AI Workflow host", WF), ("dispatcher, sweepers", WF)])
    s.cyl(x + 112, 342, 180, 84, "PostgreSQL", "highly available", size=14)
    s.rect(x + 34 + hwid, 348, hwid, 106, GUARD["tint"], GUARD["color"], 10, 1.5, "6 4")
    s.text(x + 46 + hwid, 370, "Executor pool", 13, GUARD["color"], "700")
    s.lines(x + 46 + hwid, 388, ["separate machines:", "executor service,", "container engine,", "sandbox image"], 11.3, MUTED, 15)
    s.line(x + 112, 310, x + 112, 339)
    s.line(x + 34 + hwid + hwid / 2, 310, x + 34 + hwid + hwid / 2, 345)
    s.label(x + 34 + hwid + hwid / 2 + 8, 333, "HTTPS", 11, anchor="start", bg="#FAFAFB")
    s.rect(x + 22, 476, cw - 44, 66, "#FFFFFF", "#9CA3AF", 10, 1.2, "6 4")
    s.text(x + 36, 498, "Optional", 12, INK, "700")
    s.pills(x + 36, 508, cw - 72, ["Prism-RAG", "OpenTelemetry collector", "object storage"], LINE, "#FFFFFF", INK, 11.3, 22, 6, 4)
    s.para(x + 22, 566, "Untrusted code never runs on a machine that holds tenant data or credentials.", cw - 44, 12, MUTED, 17)
    packages(x, ["+ PrismAI.Agents.Sandbox.Remote", "+ the executor image, on the pool", "+ PrismAI.Agents.PrismRag (optional)"])

    fy = H - 62
    s.swatch(L, fy, AG, "Prism-Agents")
    s.swatch(L + 130, fy, WF, "Prism AI Workflow")
    s.swatch(L + 270, fy, GUARD, "runs untrusted code")
    s.text(L, fy + 28, "Inside the Prism AI suite, Prism-RAG is the host application, and the Minimal, Standard and Scale profiles of the suite "
           "architecture are shapes 2 and 3 with Prism-RAG's roles added.", 12, MUTED)
    s.save(ARCH, "prism-agents-deployment.svg")


# ---------------------------------------------------------------- figure: tenancy and trust boundaries
def trust():
    W, H = 1340, 800
    s = Svg(W, H, "Trust boundaries of Prism-Agents: the host authenticates a caller and resolves its tenant; inside the "
            "host process every resource is held per tenant; each boundary to a model provider, tools and MCP servers, "
            "the sandbox, PostgreSQL and telemetry has a named control; content from models and tools is treated as data.",
            "Prism-Agents: tenancy and trust boundaries")
    s.title("Tenancy and trust boundaries",
            "Every piece of data belongs to one tenant, every boundary has a named control, and nothing a model writes is trusted.")
    # ---- inbound
    s.caps(36, 118, "Inbound")
    inbound = [("Caller", ["a user or a service of the host"], EXT, True),
               ("Host authenticates", ["Prism-Agents never does"], EXT, False),
               ("Tenant resolver", ["no tenant resolved: the run is refused"], AG, False),
               ("Permission check", ["reading content, deciding an approval,", "settings, deletion, audit export"], AG, False)]
    y = 132
    for i, (name, rows, p, person) in enumerate(inbound):
        h = 62 if len(rows) == 1 else 76
        s.card(36, y, 250, h, name, rows, p, tsize=13)
        if i < len(inbound) - 1:
            s.line(161, y + h + 1, 161, y + h + 17)
        y += h + 20
    s.line(288, 300, 338, 300)

    # ---- host process
    hx, hy, hw, hh = 342, 104, 470, 470
    s.rect(hx, hy, hw, hh, AG["tint"], AG["color"], 14, 1.5)
    s.caps(hx + 20, hy + 26, "Host process · trusted code", AG["color"])
    s.rect(hx + 20, hy + 40, hw - 40, 64, "#FFFFFF", AG["color"], 10, 1.2)
    s.text(hx + 34, hy + 64, "Run context", 13.5, AG["color"], "700")
    s.text(hx + 34, hy + 84, "tenant · end user · run · session · step · budget · cancellation", 11.8, MUTED)
    s.text(hx + hw - 34, hy + 64, "never shown to the model", 11.3, MUTED, anchor="end", style="italic")

    s.text(hx + 20, hy + 134, "Held per tenant, never shared between tenants", 12.5, INK, "700")
    s.pills(hx + 20, hy + 146, hw - 40, ["provider client and its credential", "MCP connection", "cache entry", "sandbox",
                                        "settings and policy", "quotas", "audit chain"], "#BFDBFE", "#FFFFFF", INK, 11.5, 22, 6, 6)
    s.text(hx + 20, hy + 232, "Checked before anything happens", 12.5, INK, "700")
    s.pills(hx + 20, hy + 244, hw - 40, ["tools given explicitly", "tool policy", "approval", "guardrails", "limits and budgets",
                                        "minimum isolation level"], "#BFDBFE", "#FFFFFF", INK, 11.5, 22, 6, 6)
    s.rect(hx + 20, hy + 318, hw - 40, 62, GUARD["tint"], GUARD["color"], 10, 1.2)
    s.text(hx + 34, hy + 342, "Fail closed", 13, GUARD["color"], "700")
    s.text(hx + 34, hy + 362, "a check that errors or times out denies the operation", 11.8, MUTED)
    s.rect(hx + 20, hy + 392, hw - 40, 62, "#FFFFFF", "#9CA3AF", 10, 1.2)
    s.text(hx + 34, hy + 416, "Untrusted by default", 13, INK, "700")
    s.text(hx + 34, hy + 436, "model output, tool results, passages and MCP descriptions are data", 11.8, MUTED)

    # ---- outbound boundaries
    ex, ew = 936, 368
    s.caps(ex, 118, "Boundaries and their controls")
    rows = [
        ("Model provider, through Prism Gateway", EXT, None, ["the tenant's own credential, fetched by the gateway", "TLS; content stays out of telemetry by default"]),
        ("Tools and MCP servers", EXT, None, ["outbound guard: no loopback, private, link-local or", "metadata address; redirects checked; address pinned"]),
        ("Sandbox · hostile code", GUARD, "6 4", ["no network, no credentials, no host files", "isolation level reported by the runtime, not by settings"]),
        ("PostgreSQL", EXT, None, ["tenant on every store call, and row-level security", "runtime role cannot change the schema or edit audit"]),
        ("Telemetry and logs", EXT, "6 4", ["identifiers and sizes only, unless capture is turned on", "redaction runs before anything is stored or exported"]),
    ]
    y = 132
    for name, p, dash, lines_ in rows:
        s.card(ex, y, ew, 78, name, lines_, p, tsize=13, dash=dash)
        s.line(hx + hw + 2, y + 39, ex - 4, y + 39, color=GUARD["color"] if p is GUARD else SEAM, marker="arrr" if p is GUARD else "arr")
        s.add(f'<rect x="{(hx + hw + ex) / 2 - 5:.1f}" y="{y + 25}" width="10" height="28" rx="3" fill="#FFFFFF" stroke="{GUARD["color"]}" stroke-width="1.5"/>')
        y += 92

    # ---- audit strip
    ay = 606
    s.rect(36, ay, W - 72, 84, "#FFFFFF", SEAM, 12, 1.5)
    s.text(56, ay + 28, "Recorded", 14, INK, "700")
    s.text(56, ay + 48, "append-only audit chain, one per tenant", 11.8, MUTED)
    s.pills(330, ay + 14, W - 72 - 310, ["every tool call", "every approval decision", "every guardrail verdict", "every sandbox execution",
                                        "every management operation", "every refused authorisation"], LINE, "#F9FAFB", INK, 11.5, 22, 6, 6)
    s.text(330, ay + 72, "Each record names tenant, actor, action, target, outcome, time and run, and refers to content by hash.", 11.5, MUTED)

    fy = H - 60
    s.add(f'<rect x="36" y="{fy - 14}" width="10" height="20" rx="3" fill="#FFFFFF" stroke="{GUARD["color"]}" stroke-width="1.5"/>')
    s.text(56, fy, "a control that every crossing passes", 12, MUTED)
    s.swatch(300, fy, GUARD, "treated as hostile")
    s.text(36, fy + 28, "The controls are the same in every Prism component where they overlap: the outbound guard is held to shared test vectors, "
           "and the audit record has one shape.", 12, MUTED)
    s.save(ARCH, "prism-agents-trust-boundaries.svg")


# ================================================================ design figures

# ---------------------------------------------------------------- run status
def run_states():
    W, H = 1280, 720
    s = Svg(W, H, "State diagram of a run: pending, running, waiting for approval, waiting for input and suspended, "
            "and the terminal states completed, failed and cancelled, with the transitions between them.",
            "Prism-Agents: run status")
    s.title("The status of a run", "A fixed set of eight. The run host is the authority for it; the run record of Prism-Agents is a projection.")

    def state(x, y, w, name, sub, kind="live"):
        if kind == "end":
            s.rect(x, y, w, 54, SEAM, None, 12)
            s.text(x + w / 2, y + 25, name, 14, "#FFFFFF", "700", "middle")
            s.text(x + w / 2, y + 43, sub, 11, "#E5E7EB", anchor="middle")
            return
        p = WF if kind == "wait" else AG
        s.rect(x, y, w, 62, p["tint"], p["color"], 12, 1.5)
        s.text(x + w / 2, y + 27, name, 14, p["color"], "700", "middle")
        s.text(x + w / 2, y + 46, sub, 11.3, MUTED, anchor="middle")

    PX, PY, PW = 110, 290, 190       # pending
    RX, RY, RW = 480, 290, 210       # running
    AX, AY, AW = 500, 118, 230       # waiting for approval
    IX, IY, IW = 500, 462, 230       # waiting for input
    SX, SY, SW = 110, 462, 190       # suspended
    EX, EW = 990, 210
    CY, FY, XY = 146, 294, 448       # completed, failed, cancelled
    s.add(f'<circle cx="60" cy="{PY + 31}" r="8" fill="{SEAM}"/>')
    s.line(69, PY + 31, PX - 4, PY + 31)
    state(PX, PY, PW, "pending", "waiting for an instance to claim it")
    state(RX, RY, RW, "running", "a host instance holds the lease")
    state(AX, AY, AW, "waiting for approval", "parked: holds no process", "wait")
    state(IX, IY, IW, "waiting for input", "parked: holds no process", "wait")
    state(SX, SY, SW, "suspended", "paused by an operator", "wait")
    state(EX, CY, EW, "completed", "a final answer", "end")
    state(EX, FY, EW, "failed", "a limit, an error or a block", "end")
    state(EX, XY, EW, "cancelled", "by a caller or an operator", "end")

    # pending -> running
    s.line(PX + PW + 2, PY + 31, RX - 4, PY + 31)
    s.label((PX + PW + RX) / 2, PY + 23, "claimed")
    # running <-> waiting for approval
    s.line(RX + 50, RY - 2, RX + 50, AY + 66)
    s.label(RX + 58, 234, "needs a decision", anchor="start")
    s.line(RX + 180, AY + 64, RX + 180, RY - 4)
    s.label(RX + 188, 250, "every decision is in", anchor="start")
    # running <-> waiting for input
    s.line(RX + 50, RY + 64, RX + 50, IY - 4)
    s.label(RX + 58, 404, "asks the user", anchor="start")
    s.line(RX + 180, IY - 2, RX + 180, RY + 66)
    s.label(RX + 188, 420, "the answer arrives", anchor="start")
    # running -> suspended -> pending
    s.path([(RX + 14, RY + 64), (RX + 14, SY + 22), (SX + SW + 4, SY + 22)])
    s.label(398, SY + 14, "suspend, at the next step")
    s.line(SX + SW / 2, SY - 2, SX + SW / 2, PY + 66)
    s.label(SX + SW / 2 + 8, 412, "resume", anchor="start")
    # recovery loop
    s.add(f'<path d="M{RX + 40} {RY - 2} C{RX + 40} {RY - 50} {RX - 14} {RY - 50} {RX + 6} {RY - 6}" fill="none" stroke="{FAINT}" '
          f'stroke-width="1.8" stroke-dasharray="5 4" marker-end="url(#arrf)"/>')
    s.text(RX - 20, RY - 46, "process lost: another instance", 11.3, FAINT, anchor="end")
    s.text(RX - 20, RY - 31, "resumes from the last checkpoint", 11.3, FAINT, anchor="end")
    # running -> terminals
    s.path([(RX + RW + 2, RY + 16), (950, RY + 16), (950, CY + 27), (EX - 4, CY + 27)])
    s.path([(RX + RW + 2, RY + 31), (EX - 4, RY + 31)])
    s.path([(RX + RW + 2, RY + 46), (900, RY + 46), (900, XY + 20), (EX - 4, XY + 20)])
    # parked -> failed, parked -> cancelled
    s.path([(AX + AW + 2, AY + 16), (EX + EW + 26, AY + 16), (EX + EW + 26, FY + 27), (EX + EW + 4, FY + 27)],
           color=FAINT, marker="arrf", width=1.6)
    s.label(860, AY + 8, "an expiry that ends the run", fill=FAINT)
    s.path([(IX + IW + 2, IY + 31), (EX - 4, IY + 31)], color=FAINT, marker="arrf", width=1.6)
    s.label(815, IY + 23, "cancel while parked", fill=FAINT)

    fy = H - 118
    s.rect(36, fy, W - 72, 96, "#FAFAFB", "#E5E7EB", 10, 1)
    s.text(54, fy + 26, "failed carries the reason the run ended", 12, INK, "700")
    s.pills(54, fy + 36, W - 108, ["step limit", "token budget", "cost budget", "time limit", "loop detected", "model or tool error",
                                   "guardrail block", "output invalid", "agent version unavailable", "quota exhausted", "approval expired"],
            LINE, "#FFFFFF", INK, 11.3, 22, 6, 6)
    s.text(54, fy + 82, "An operation that the status does not allow is refused: answering a run that is not waiting, resuming one that is not "
           "suspended, cancelling one that has ended.", 11.5, MUTED)
    s.save(DESIGN, "run-status.svg")


# ---------------------------------------------------------------- audit chain
def audit_chain():
    W, H = 1280, 566
    s = Svg(W, H, "The audit chain: each record of a tenant carries the hash of the previous record of that tenant; "
            "records refer to content by hash; verification walks the chain and reports the first broken link.",
            "Prism-Agents: audit chain")
    s.title("The audit chain", "One append-only trail per deployment, chained per tenant. A changed or missing record breaks every hash after it.")
    bw, bh, gap = 290, 214, 46
    x0, y0 = 36, 112
    recs = [("41", "tool.call", "tool:refund_order", "succeeded"),
            ("42", "approval.decision", "approval:01JF…", "approved"),
            ("43", "sandbox.execution", "sandbox:py", "exit 0")]
    for i, (seq, action, target, outcome) in enumerate(recs):
        x = x0 + i * (bw + gap)
        s.rect(x, y0, bw, bh, "#FFFFFF", SEAM, 12, 1.5)
        s.text(x + 16, y0 + 26, f"record {seq}", 14, INK, "700")
        s.text(x + bw - 16, y0 + 26, "tenant acme", 11.5, MUTED, anchor="end")
        rows = [("actor", "user:maria" if i != 2 else "agent:analyst"), ("action", action), ("target", target), ("outcome", outcome),
                ("time", "2026-12-22T10:1%d:07Z" % (4 + i)), ("run", "01JF8Q…K2"), ("details", "identifiers and hashes")]
        yy = y0 + 50
        for k, v in rows:
            s.text(x + 16, yy, k, 11.3, FAINT)
            s.text(x + 82, yy, v, 11.3, INK, mono=(k in ("action", "target", "run", "time")))
            yy += 17
        s.rect(x + 12, y0 + bh - 52, bw - 24, 20, MAF["tint"], None, 4)
        s.text(x + 18, y0 + bh - 38, "prev_hash  " + ("9c41…e07a" if i == 0 else ("5d2f…1b90" if i == 1 else "a77e…c3d4")), 11, MUTED, mono=True)
        s.rect(x + 12, y0 + bh - 28, bw - 24, 20, AG["tint"], None, 4)
        s.text(x + 18, y0 + bh - 14, "hash       " + ("5d2f…1b90" if i == 0 else ("a77e…c3d4" if i == 1 else "08b6…f512")), 11, AG["color"], mono=True)
        if i:
            xa = x - gap
            s.path([(xa - 12 + 0, y0 + bh - 18), (xa + gap / 2, y0 + bh - 18), (xa + gap / 2, y0 + bh - 42), (x + 10, y0 + bh - 42)], color=AG["color"], marker="arrb", width=1.8)
    # formula
    fx = x0 + 3 * (bw + gap) - 6
    s.rect(fx, y0, W - 36 - fx, bh, AG["tint"], AG["color"], 12, 1.5)
    s.text(fx + 14, y0 + 26, "How a hash is made", 13.5, AG["color"], "700")
    s.lines(fx + 14, y0 + 50, ["SHA-256 over:", "  the previous hash", "  the sequence number", "  the record's fields,", "  in a fixed order", "", "published, so an export", "can be verified without", "the framework"], 11.5, MUTED, 16.5)

    # content by hash
    cy = y0 + bh + 40
    s.rect(36, cy, 600, 124, "#FFFFFF", "#9CA3AF", 12, 1.2, "6 4")
    s.text(54, cy + 26, "Content lives elsewhere, and can be deleted", 13.5, INK, "700")
    s.lines(54, cy + 48, ["Message text, tool arguments and tool results stay in the session and run stores.",
                          "An audit record holds only their SHA-256, so deleting a session or a user's memory",
                          "leaves the chain intact, and the record still proves what was done."], 11.8, MUTED, 17)
    s.path([(181, y0 + bh + 2), (181, cy - 4)], dashed=True, color=FAINT, marker="arrf", width=1.6)
    s.label(190, y0 + bh + 24, "by hash", anchor="start")

    s.rect(668, cy, W - 36 - 668, 124, "#FFFFFF", SEAM, 12, 1.5)
    s.text(686, cy + 26, "Kept honest by", 13.5, INK, "700")
    s.pills(686, cy + 40, W - 36 - 668 - 36, ["insert and read only for the runtime role", "a trigger refuses update and delete",
                                             "verify: reports the first broken link", "export per tenant and time range",
                                             "an anchor record when old records are purged"], LINE, "#F9FAFB", INK, 11.3, 22, 6, 6)

    fy = H - 34
    s.text(36, fy, "Prism AI Workflow and Prism-RAG write into the same trail through its interface, so a deployment has one audit trail with one export and one verification.", 12, MUTED)
    s.save(DESIGN, "audit-chain.svg")


# ---------------------------------------------------------------- tenant isolation layers
def isolation_layers():
    W, H = 1280, 640
    s = Svg(W, H, "Layers of tenant isolation, from the outside in: the tenant resolver, store interfaces that require a "
            "tenant, the PostgreSQL adapter that sets the tenant for each transaction, row-level security, database roles, "
            "and the isolation test suite that attacks all of them.", "Prism-Agents: tenant isolation layers")
    s.title("Tenant isolation, layer by layer", "A request has to pass every layer. A defect in one is caught by the next.")
    layers_ = [
        ("1", "Resolution", "ITenantResolver, supplied by the host",
         "A run for which no tenant is resolved is refused. A single-tenant host gets one default tenant and writes no tenancy code.", AG),
        ("2", "Store interfaces", "the tenant is a required argument",
         "No operation reads or writes across tenants, except management operations with a permission of their own, which are audited.", AG),
        ("3", "Process", "nothing is shared between tenants",
         "Provider clients and their credentials, MCP connections, cache entries and sandboxes are keyed by tenant and never handed to another.", AG),
        ("4", "Database session", "the adapter names the tenant in every transaction",
         "set_config('prism.tenant_id', …, true) is sent with the statements it protects, so the setting cannot outlive its transaction.", MAF),
        ("5", "Row-level security", "a policy on every tenant-owned table",
         "A query issued without a tenant returns no rows. The run host's tables carry the same policy as the tables of Prism-Agents.", MAF),
        ("6", "Database roles", "the runtime role owns nothing",
         "It cannot bypass a policy, change the schema, or update or delete an audit record. Migrations run under a separate, privileged role.", MAF),
    ]
    x0, y0, lw, lh = 36, 104, 880, 68
    for i, (n, name, how, what, p) in enumerate(layers_):
        y = y0 + i * (lh + 10)
        s.rect(x0, y, lw, lh, p["tint"], p["color"], 10, 1.5)
        s.num(x0 + 26, y + 34, n, p["color"], 13)
        s.text(x0 + 52, y + 28, name, 14, p["color"] if p is AG else INK, "700")
        s.text(x0 + 52, y + 48, how, 11.5, MUTED, style="italic")
        s.lines(x0 + 330, y + 28, wrap(what, lw - 350, 11.5), 11.5, MUTED, 16)
    # request arrow on the left
    # suite on the right
    rx = x0 + lw + 34
    rw = W - 36 - rx
    s.rect(rx, y0, rw, 6 * lh + 50, GUARD["tint"], GUARD["color"], 12, 1.5, "6 4")
    s.text(rx + 18, y0 + 30, "Isolation suite", 15, GUARD["color"], "700")
    s.text(rx + 18, y0 + 50, "attacks every layer, on every store adapter", 11.5, MUTED)
    s.lines(rx + 18, y0 + 84, ["Two tenants with data of the same shape.", "From tenant A, with B's identifiers:"], 12, INK, 18)
    items = ["read, list, update and delete every record type", "guessed and forged identifiers",
             "a transaction with no tenant set", "a transaction that names another tenant",
             "raw SQL under the runtime role", "the run host's tables: instances, events,", "  checkpoints, requests, approvals",
             "files, checkpoints and audit records"]
    yy = y0 + 132
    for it in items:
        if not it.startswith("  "):
            s.add(f'<circle cx="{rx + 24}" cy="{yy - 4}" r="2.5" fill="{GUARD["color"]}"/>')
        s.text(rx + 36, yy, it.strip(), 11.8, MUTED)
        yy += 19
    s.text(rx + 18, yy + 22, "Every answer must be: not found, refused,", 12, INK, "600")
    s.text(rx + 18, yy + 40, "or no rows. No data of B may appear.", 12, INK, "600")
    for i in range(6):
        y = y0 + i * (lh + 10) + lh / 2
        s.line(rx - 3, y, x0 + lw + 5, y, color=GUARD["color"], marker="arrr", width=1.6)

    fy = H - 30
    s.swatch(36, fy, AG, "in Prism-Agents")
    s.swatch(200, fy, MAF, "in PostgreSQL")
    s.text(380, fy, "A tenant can also be given a database of its own, through a connection resolver, for isolation or data residency.", 12, MUTED)
    s.save(DESIGN, "tenant-isolation-layers.svg")


# ---------------------------------------------------------------- architecture: where state lives
def state_places():
    W, H = 1340, 716
    s = Svg(W, H, "Where state lives: conversation history through Microsoft Agent Framework's storage extension points, "
            "execution state in the run host's stores, and what only Prism-Agents knows in its own stores; PostgreSQL "
            "implements all three, in one database with one schema per product.", "Prism-Agents: where state lives")
    s.title("Where state lives", "Three places, each behind an interface. PostgreSQL implements all three by default, so one backup covers a deployment.")
    L = 36
    cw, gap = 410, 19
    cols = [
        (MAF, "Conversation", "through the framework's storage extension points",
         "ChatHistoryProvider · AgentSession",
         ["sessions", "messages, in order", "serialised session state", "the agent that holds the conversation"],
         "What successive runs share. History is always read from here, never from a provider's own conversation storage, "
         "so an agent behaves the same on every provider."),
        (WF, "Execution", "in the run host's stores",
         "IRunHost · Prism AI Workflow's store interfaces",
         ["instance, status and lease", "checkpoints", "event history", "pending requests", "approvals and decisions", "gate policies"],
         "The authority for where a run stands, who holds it and what it waits for. A checkpoint holds a cursor into "
         "the journal on the right, never message content."),
        (AG, "What only Prism-Agents knows", "in its own store interfaces",
         "IRunStore · IStepJournal · IAuditStore · IFileStore · …",
         ["run record", "step journal: model responses", "tool calls and results", "context supplied, with sources",
          "usage and quotas", "tenant settings", "audit chain", "files"],
         "The run record is a projection of the instance, and adds the agent and its version, the session, usage and the "
         "reason the run ended. The journal is what makes a resumed step repeat nothing it has already done."),
    ]
    for i, (p, name, where, iface, items, note) in enumerate(cols):
        x = L + i * (cw + gap)
        by = s.head(x, 104, cw, 318, p, name, None, 15.5, 38)
        s.text(x + 18, by + 24, where, 12.3, INK, style="italic")
        s.text(x + 18, by + 46, iface, 11, MUTED, mono=True)
        yb = s.pills(x + 18, by + 60, cw - 36, items, p["color"], "#FFFFFF", INK, 11.5, 22, 6, 6)
        s.para(x + 18, by + 184, note, cw - 36, 11.8, MUTED, 17)
    # links between the columns
    lx1, lx2 = L + cw, L + cw + gap
    s.text(L + cw + gap / 2 + cw + gap + 0, 520, "", 1)
    y = 446
    s.rect(L, y, W - 72, 46, "#FAFAFB", "#E5E7EB", 10, 1)
    s.text(L + 18, y + 28, "Tied together by", 12.3, INK, "700")
    s.pills(L + 150, y + 11, W - 72 - 170,
            ["tenant id: the same in every row", "run id: the idempotency key of the instance", "session id", "step index and tool-call id",
             "approval id"], LINE, "#FFFFFF", INK, 11.5, 22, 6, 6)

    # database
    cx = W / 2
    s.cyl(cx, 522, 560, 128, "PostgreSQL", "one database, row-level security on every tenant-owned table", size=15)
    s.pill(cx - 176, 602, "schema prism_agents", AG["color"], "#FFFFFF", AG["color"], 11, 21, mono=True)
    s.pill(cx + 6, 602, "schema prism_workflow", WF["color"], "#FFFFFF", WF["color"], 11, 21, mono=True)
    s.text(L, 566, "In-memory implementations", 12, INK, "700")
    s.lines(L, 584, ["of all three ship in the core,", "for development and tests."], 11.8, MUTED, 16)
    s.text(W - 36, 566, "Other databases and object storage", 12, INK, "700", "end")
    s.lines(W - 36, 584, ["arrive as separate packages,", "each held to the same conformance suite."], 11.8, MUTED, 16, anchor="end")
    for i in range(3):
        xx = L + i * (cw + gap) + cw / 2
        s.line(xx, 424, xx, 443, color=FAINT, marker=None, width=1.5)
    s.save(ARCH, "prism-agents-state.svg")


# ---------------------------------------------------------------- design 08: the run graph on Prism AI Workflow
def run_graph():
    W, H = 1340, 800
    s = Svg(W, H, "The workflow graph of an agent run on Prism AI Workflow: a start node, a turn node that loops on itself "
            "once per step so that each step ends at a checkpoint, a request port on which the run parks until the "
            "approvals of a step are decided, a request port for questions to the user, a finish node, and gate "
            "declarations per tool that carry approval policy.", "Prism-Agents: the run graph on Prism AI Workflow")
    s.title("An agent run as a Prism AI Workflow instance",
            "One workflow per agent version. The loop is a cycle in the graph, so every step is a superstep and ends at a checkpoint.")

    def node(x, y, w, h, name, rows, p=AG, mono=True):
        s.rect(x, y, w, h, p["tint"], p["color"], 12, 1.6)
        s.text(x + w / 2, y + 26, name, 14, p["color"] if p is not MAF else INK, "700", "middle", mono=mono)
        s.lines(x + w / 2, y + 46, rows, 11.3, MUTED, 15.5, anchor="middle")

    # graph area
    gx, gy, gw, gh = 36, 104, 850, 470
    s.rect(gx, gy, gw, gh, "#FAFAFB", "#D1D5DB", 14, 1.2)
    s.caps(gx + 20, gy + 26, "Workflow agent.<name> · version = agent version")
    SX, SY = gx + 30, gy + 196
    TX, TY, TW, TH = gx + 250, gy + 150, 300, 150
    node(SX, SY, 150, 62, "start", ["reads the run cursor"])
    s.rect(TX, TY, TW, TH, AG["tint"], AG["color"], 12, 1.8)
    s.text(TX + TW / 2, TY + 28, "turn", 15, AG["color"], "700", "middle", mono=True)
    s.lines(TX + TW / 2, TY + 50, ["one step of the agent:", "model call, screening, tool calls,", "journal, step commit"], 11.5, MUTED, 16, anchor="middle")
    s.pill(TX + 70, TY + 108, "the engine, not the graph", "#BFDBFE", "#FFFFFF", INK, 11.3, 22)
    FX, FY = gx + 670, gy + 250
    node(FX, FY, 150, 62, "finish", ["yields the outcome"])
    DX, DY = gx + 250, gy + 38
    node(DX, DY, 300, 76, "decisions", ["request port: parks until the approvals", "of this step are decided"], WF)
    IX, IY = gx + 250, gy + 346
    node(IX, IY, 300, 76, "input", ["request port: parks until the user", "answers a question"], WF)
    # edges
    s.line(SX + 152, SY + 31, TX - 4, SY + 31)
    s.line(TX + TW + 2, FY + 31, FX - 4, FY + 31)
    s.label((TX + TW + FX) / 2, FY + 23, "finished", bg="#FAFAFB")
    s.line(TX + 90, TY - 2, TX + 90, DY + 80)
    s.line(TX + 210, DY + 78, TX + 210, TY - 4)
    s.label(TX + 82, TY - 18, "needs approval", anchor="end", bg="#FAFAFB")
    s.label(TX + 218, TY - 18, "decided", anchor="start", bg="#FAFAFB")
    s.line(TX + 90, TY + TH + 2, TX + 90, IY - 4)
    s.line(TX + 210, IY - 2, TX + 210, TY + TH + 4)
    s.label(TX + 82, TY + TH + 30, "asks the user", anchor="end", bg="#FAFAFB")
    s.label(TX + 218, TY + TH + 30, "answered", anchor="start", bg="#FAFAFB")
    # self loop
    s.add(f'<path d="M{TX + TW + 2} {TY + 16} C{TX + TW + 78} {TY - 10} {TX + TW + 78} {TY + 84} {TX + TW + 4} {TY + 60}" '
          f'fill="none" stroke="{AG["color"]}" stroke-width="2.2" marker-end="url(#arrb)"/>')
    s.text(TX + TW + 70, TY + 22, "next step", 12, AG["color"], "700")
    s.text(TX + TW + 70, TY + 38, "superstep boundary:", 11.3, MUTED)
    s.text(TX + TW + 70, TY + 53, "a checkpoint", 11.3, MUTED)
    # policy subjects
    py = gy + 440
    s.text(gx + 30, py + 4, "Declared for policy, never traversed", 12, INK, "700")
    s.pills(gx + 270, py - 13, gw - 290, ["tool:search_orders", "tool:refund_order", "risk:destructive"],
            WF["color"], WF["tint"], INK, 11, 22, 6, 6, mono=True)
    s.text(gx + 30, py + 24, "A gate declaration per tool, and per risk class for tools that are bound at run time. Tenants tighten them through Prism AI Workflow's node configuration.", 11.3, MUTED)

    # right: who does what
    rx = gx + gw + 22
    rw = W - 36 - rx
    by = s.head(rx, gy, rw, 226, WF, "Prism AI Workflow owns", None, 14.5, 36)
    s.pills(rx + 16, by + 14, rw - 32, ["the lease and its renewal", "one checkpoint per superstep", "resumption on any instance",
                                        "the park: no process is held", "the approval queue and its rules", "the event history",
                                        "retry after a process failure", "drain at shutdown"], WF["color"], "#FFFFFF", INK, 11.3, 22, 6, 6)
    by2 = s.head(rx, gy + 244, rw, 226, AG, "Prism-Agents owns", None, 14.5, 36)
    s.pills(rx + 16, by2 + 14, rw - 32, ["what a step does", "the journal that makes a step repeatable", "which calls need approval",
                                         "what the approver is shown", "limits across the tree", "the final failure decision",
                                         "run record and usage"], AG["color"], "#FFFFFF", INK, 11.3, 22, 6, 6)

    # mapping strip
    my = gy + gh + 26
    s.rect(36, my, W - 72, 112, "#FFFFFF", SEAM, 12, 1.5)
    s.text(54, my + 28, "How a run maps onto an instance", 13.5, INK, "700")
    rows = [("run id", "the instance's idempotency key and correlation id"), ("tenant", "the instance's tenant"),
            ("agent and version", "workflow name and version, resolved by a source on every claim"),
            ("run cursor", "the instance's context and the message on the loop: run, step, format version")]
    for i, (k, v) in enumerate(rows):
        cx0 = 54 + (i % 2) * 640
        cy0 = my + 54 + (i // 2) * 26
        s.text(cx0, cy0, k, 12, AG["color"], "700")
        s.text(cx0 + 130, cy0, v, 12, MUTED)
    fy = H - 30
    s.swatch(36, fy, AG, "a node of Prism-Agents")
    s.swatch(232, fy, WF, "a Prism AI Workflow or framework construct")
    s.text(W - 36, fy, "In process, the same turn runs in a plain loop: no instance, no checkpoint, no durability.", 12, MUTED, anchor="end")
    s.save(DESIGN, "run-graph-prism-workflow.svg")


# ---------------------------------------------------------------- design 08: approval of a tool call, durable
def approval_sequence():
    lanes = [("Approver", EXT, True), ("Host application", EXT, False), ("Prism-Agents", AG, False),
             ("Prism AI Workflow", WF, False), ("Model provider", EXT, False), ("Tool", EXT, False)]
    P, H, A, F, M, T = range(6)
    steps = [
        (A, M, "Model call for step k", False),
        (M, A, "Asks for a tool call", True),
        (A, A, "Journal the response, then screen the call: policy says approval", False),
        (A, F, "Raise an approval: assignees, quorum, expiry", False),
        (A, F, "Send the step's approvals to the decisions port", False),
        (F, H, "approval.requested, then the run is parked", True, 104),
        (P, H, "Approve, reject with a reason, or edit the arguments", False),
        (H, F, "Apply the decision: assignee and quorum are checked", False),
        (F, A, "approval.decided", True),
        (A, F, "Answer the request with every decision of the step", False),
        (F, A, "Resume step k from its checkpoint", False),
        (A, A, "Replay the journalled response: the model is not asked again", False),
        (A, T, "Execute with the same call id, and the edited arguments if any", False),
        (T, A, "Result", True),
        (A, A, "Record the result and the audit record, commit the step", False),
        (A, F, "Next step: superstep boundary, checkpoint", False),
    ]
    sequence(DESIGN, "approval-sequence.svg",
             "Sequence of a tool-call approval under the Prism AI Workflow host: the model asks for a tool call, Prism-Agents "
             "journals the response and raises an approval, the run parks with no process held, an approver decides, the "
             "run resumes from its checkpoint, replays the journalled response and executes the call.",
             "A tool call that needs approval",
             "Under the Prism AI Workflow host. A rejection takes the same path: its reason becomes the tool result, and the run continues.",
             lanes, steps, lane_w=212, left=124,
             bands=[(6, "Parked: no process, thread or lease is held while the approver decides, for minutes or for days, across restarts",
                     "#FEF3C7", "#92400E")],
             footer="The approval sits in the same queue as the approvals of business workflows")


# ---------------------------------------------------------------- design 02: domain model
def domain_model():
    W, H = 1340, 760
    s = Svg(W, H, "Entities of Prism-Agents by the place that holds them: session and message in the conversation; "
            "agent version, run, step, tool call, context item, usage record, file and audit record in the stores of "
            "Prism-Agents; instance, checkpoint, event, approval, request and gate policy in the run host.",
            "Prism-Agents: domain model")
    s.title("What is stored, and how it hangs together", "Every box is a table. Every row carries its tenant, except an agent version.")
    R = [176, 300, 424, 548]
    BH = 62

    def zone(x, w, p, name, sub):
        s.rect(x, 104, w, 540, p["tint"], p["color"], 14, 1.2)
        s.text(x + 18, 130, name, 14, p["color"] if p is not MAF else INK, "700")
        s.text(x + 18, 148, sub, 11.3, MUTED)

    def ent(x, y, w, name, sub, p):
        s.rect(x, y, w, BH, "#FFFFFF", p["color"], 10, 1.5)
        s.text(x + 14, y + 26, name, 13.5, INK, "700")
        s.text(x + 14, y + 45, sub, 11.2, MUTED)

    zone(36, 296, MAF, "Conversation", "through the framework's extension points")
    zone(352, 508, AG, "What only Prism-Agents knows", "its own store interfaces")
    zone(880, 424, WF, "Execution", "the run host's stores")

    # conversation
    ent(60, R[0], 248, "Session", "the history that runs share", MAF)
    ent(60, R[1], 248, "Message", "one entry, in order", MAF)
    s.line(184, R[0] + BH + 2, 184, R[1] - 4)
    s.label(192, (R[0] + BH + R[1]) / 2 + 4, "1 to many", anchor="start", bg=MAF["tint"])

    # prism-agents
    C1, C2, CW = 376, 628, 208
    ent(C1, R[0], CW, "Agent version", "name, version, configuration hash", AG)
    ent(C2, R[0], CW, "Run", "one execution; may have a parent", AG)
    ent(C1, R[1], CW, "Context item", "what a provider supplied, with sources", AG)
    ent(C2, R[1], CW, "Step", "one model call and its response", AG)
    ent(C1, R[2], CW, "Usage record", "tokens and cost of one model call", AG)
    ent(C2, R[2], CW, "Tool call", "arguments, verdict, decision, result", AG)
    ent(C1, R[3], CW, "File", "received or produced by a run", AG)
    ent(C2, R[3], CW, "Audit record", "one fact, chained to the previous", AG)
    cx2 = C2 + CW / 2
    s.line(cx2, R[0] + BH + 2, cx2, R[1] - 4)
    s.label(cx2 + 8, (R[0] + BH + R[1]) / 2 + 4, "1 to many", anchor="start", bg=AG["tint"])
    s.line(cx2, R[1] + BH + 2, cx2, R[2] - 4)
    s.label(cx2 + 8, (R[1] + BH + R[2]) / 2 + 4, "1 to many", anchor="start", bg=AG["tint"])
    s.line(C2 - 2, R[1] + BH / 2, C1 + CW + 4, R[1] + BH / 2)
    s.line(C2 - 2, R[0] + BH / 2, C1 + CW + 4, R[0] + BH / 2, dashed=True, color=FAINT, marker="arrf")
    s.label((C1 + CW + C2) / 2, R[0] + BH / 2 - 8, "under", bg=AG["tint"])
    s.path([(C2 + 30, R[1] + BH + 2), (C2 + 30, R[2] - 26), (C1 + CW / 2, R[2] - 26), (C1 + CW / 2, R[2] - 4)])
    s.path([(cx2 - 60, R[2] + BH + 2), (cx2 - 60, R[3] - 4)], dashed=True, color=FAINT, marker="arrf")
    s.label(cx2 - 52, (R[2] + BH + R[3]) / 2 + 4, "audited, by hash", anchor="start", bg=AG["tint"])
    # session -> run, routed above the agent version
    s.path([(308, R[0] + 20), (330, R[0] + 20), (330, 164), (cx2 - 40, 164), (cx2 - 40, R[0] - 4)])
    s.label(610, 159, "has runs", bg=AG["tint"])
    # run -> file, down the far left of the zone
    s.path([(C2 + 14, R[0] + BH + 2), (C2 + 14, R[0] + BH + 22), (C1 - 12, R[0] + BH + 22), (C1 - 12, R[3] + BH / 2), (C1 - 4, R[3] + BH / 2)],
           color=SEAM)

    # execution
    E1, E2, EW = 904, 1100, 180
    ent(E1, R[0], EW + 196, "Instance", "status, lease, latest checkpoint; the authority for a run", WF)
    ent(E1, R[1], EW, "Checkpoint", "a cursor, per step", WF)
    ent(E2, R[1], EW, "Event", "the run's history", WF)
    ent(E1, R[2], EW, "Approval", "request and decisions", WF)
    ent(E2, R[2], EW, "Request", "a question, parked", WF)
    ent(E1, R[3], EW + 196, "Gate policy", "a tenant's approval policy, per agent version and tool", WF)
    tx = E1 + EW + 8
    s.line(tx, R[0] + BH + 2, tx, R[2] + BH / 2, marker=None)
    for yy in (R[1] + BH / 2, R[2] + BH / 2):
        s.line(tx, yy, E1 + EW + 1, yy, marker=None)
        s.line(tx, yy, E2 - 1, yy, marker=None)
    # cross-zone links
    s.line(C2 + CW + 2, R[0] + BH / 2, E1 - 4, R[0] + BH / 2, color=WF["color"], marker="arrw")
    s.label((C2 + CW + E1) / 2, R[0] + BH / 2 - 9, "run id", bg="#FFFFFF", weight="600", fill=INK)
    s.line(C2 + CW + 2, R[2] + BH / 2, E1 - 4, R[2] + BH / 2, color=WF["color"], marker="arrw")
    s.label((C2 + CW + E1) / 2, R[2] + BH / 2 - 9, "approval id", bg="#FFFFFF", weight="600", fill=INK)

    fy = 672
    s.rect(36, fy, W - 72, 56, "#FFFFFF", SEAM, 12, 1.5)
    s.text(56, fy + 24, "Deleting a session", 12.5, INK, "700")
    s.text(56, fy + 42, "removes its messages, its runs, their steps, tool calls, context items and files, and the run host's records of each run.", 11.8, MUTED)
    s.text(W - 56, fy + 24, "What stays", 12.5, INK, "700", "end")
    s.text(W - 56, fy + 42, "audit records and usage records: they hold identifiers and hashes, never content.", 11.8, MUTED, anchor="end")
    s.save(DESIGN, "domain-model.svg")


# ---------------------------------------------------------------- design 04: one step
def step_execution():
    lanes = [("Run host", WF, False), ("Stepper", AG, False), ("Journal and stores", AG, False),
             ("Model gateway", EXT, False), ("Tool pipeline", AG, False)]
    H, S, J, M, T = range(5)
    steps = [
        (H, S, "Advance, with the cursor", False),
        (S, J, "Read the journal view, the history and the counters", False),
        (S, M, "Call the model: budget reserved, then settled", False),
        (M, S, "The response; each delta is forwarded as it arrives", True),
        (S, S, "Screen each requested call: hooks, policy, guardrails, approval rules", False),
        (S, J, "T1 · record the response and the verdicts", False, 52),
        (S, T, "Invoke each call through the function-invoking client", False),
        (T, J, "T3 · mark the call started, where the tool can change state", False),
        (T, J, "T4 · record the result with its audit record", False),
        (T, S, "The result; Terminate is set on the last call", True, 52),
        (S, J, "T5 · commit the step: messages, usage, quotas, counters", False),
        (S, H, "Continue, Wait or Finished", True),
        (H, H, "Checkpoint, under a durable host", False),
    ]
    sequence(DESIGN, "step-execution.svg",
             "Sequence of one step of an agent run: the run host advances the stepper, which reads the journal, calls "
             "the model through the gateway, screens and records the requested calls, executes them through the tool "
             "pipeline, records each result, commits the step and returns an outcome to the host.",
             "One step",
             "One model call and the tool calls its response requests. T1 to T5 are the writes to the journal; T2 records decisions after a wait.",
             lanes, steps, lane_w=250, left=140,
             footer="A step that is entered again reads the journal first: a recorded response is not asked for again, a recorded result is not executed again")


# ---------------------------------------------------------------- design 05: the gateway pipeline
def gateway_pipeline():
    W, H = 1280, 890
    s = Svg(W, H, "The model gateway as a stack of chat-client decorators: above it the framework's function-invoking "
            "client, the step journal and the context strategy; then budget, fallback, usage and cost, retry, "
            "redaction, telemetry, model metadata and rate limiting; and at the bottom the provider's client.",
            "Prism-Agents: the model gateway")
    s.title("The model gateway", "Every model call passes these decorators, outermost first. Each is an IChatClient around the next.")
    bx, bw, bh, gap = 150, 700, 46, 8
    y = 108
    above = [
        (MAF, "FunctionInvokingChatClient", "the framework's loop: invokes the tools a response asks for"),
        (AG, "StepJournalChatClient", "replays the recorded response of a step, or records a new one and screens its calls"),
        (AG, "ContextStrategyChatClient", "applies the context strategy, then checks that no tool call lost its result"),
    ]
    rows = [
        ("1", "BudgetChatClient", "refuses what the run cannot afford; reserves, then settles with the usage"),
        ("2", "FallbackChatClient", "tries the next model when the one before has failed for good"),
        ("3", "UsageMeteringChatClient", "one record per model tried: tokens, cost, outcome, attempts"),
        ("4", "RetryChatClient", "transient failures: backoff with jitter, honours retry-after"),
        ("5", "RedactionChatClient", "optional: rewrites outbound text"),
        ("6", "OpenTelemetryChatClient", "a span and metrics for each attempt; content off by default"),
        ("7", "ModelMetadataChatClient", "names the provider and the model for telemetry"),
        ("8", "RateLimitingChatClient", "optional: requests and tokens a minute, per tenant and connection"),
    ]
    s.caps(bx, y - 8, "Above the gateway")
    for p, name, what in above:
        s.rect(bx, y, bw, bh, p["tint"], p["color"], 10, 1.5)
        s.text(bx + 16, y + 20, name, 12.5, INK if p is MAF else p["color"], "700", mono=True)
        s.text(bx + 16, y + 37, what, 11.3, MUTED)
        y += bh + gap
    jy = 108 + (bh + gap) + bh / 2
    s.line(bx + bw + 4, jy, bx + bw + 44, jy, color=AG["color"], marker=None, width=1.6)
    s.text(bx + bw + 52, jy - 6, "A replayed step stops here:", 12, AG["color"], "700")
    s.text(bx + bw + 52, jy + 11, "the provider is not called, nothing is", 11.5, MUTED)
    s.text(bx + bw + 52, jy + 27, "reserved, no usage is recorded.", 11.5, MUTED)

    y += 22
    g0 = y
    s.caps(bx, y - 8, "The gateway", AG["color"])
    for n, name, what in rows:
        opt = what.startswith("optional")
        s.rect(bx, y, bw, bh, "#FFFFFF" if opt else AG["tint"], AG["color"], 10, 1.5, "6 4" if opt else None)
        s.num(bx - 26, y + bh / 2, n, AG["color"], 12)
        s.text(bx + 16, y + 20, name, 12.5, AG["color"], "700", mono=True)
        s.text(bx + 16, y + 37, what, 11.3, MUTED)
        y += bh + gap
    g1 = y - gap
    # brackets on the right
    def bracket(y0, y1, lines_):
        x = bx + bw + 14
        s.path([(x, y0 + 4), (x + 12, y0 + 4), (x + 12, y1 - 4), (x, y1 - 4)], marker=None, color=FAINT, width=1.5)
        s.lines(x + 26, (y0 + y1) / 2 - (len(lines_) - 1) * 8 + 4, lines_, 11.8, MUTED, 16.5)
    bracket(g0, g0 + 3 * (bh + gap) - gap, ["Made for each call:", "they carry the run, its", "budget and its tenant."])
    bracket(g0 + 3 * (bh + gap), g1, ["Built once and cached for a", "tenant, a connection, a model,", "a credential version and a", "content-capture choice.",
                                          "", "A cached client expires with", "its credential."])

    y += 14
    s.rect(bx, y, bw, bh + 6, "#FFFFFF", SEAM, 10, 1.5)
    s.num(bx - 26, y + (bh + 6) / 2, "9", SEAM, 12)
    s.text(bx + 16, y + 22, "The provider's client", 13, INK, "700")
    s.text(bx + 16, y + 40, "the SDK's IChatClient under an error-mapping decorator; the SDK's own retries are off", 11.3, MUTED)
    py = y + bh + 6
    s.line(bx + bw / 2, py + 2, bx + bw / 2, py + 30)
    s.rect(bx + 180, py + 32, bw - 360, 40, "#FFFFFF", "#9CA3AF", 10, 1.2)
    s.text(bx + bw / 2, py + 57, "Anthropic · OpenAI · Ollama", 12.5, INK, "600", "middle")

    # request / stream arrows on the left
    lx = 70
    s.line(lx, 112, lx, py - 8, color=SEAM)
    s.text(lx - 8, 330, "request", 11.5, MUTED, anchor="end")
    s.line(lx + 22, py - 8, lx + 22, 116, color=FAINT, marker="arrf", dashed=True)
    s.add(f'<text x="{lx + 40}" y="520" font-size="11.5" fill="{MUTED}" transform="rotate(-90 {lx + 40} 520)" text-anchor="middle">each streamed update is forwarded at once</text>')
    s.save(DESIGN, "model-gateway-pipeline.svg")


# ---------------------------------------------------------------- design 06: the tool pipeline
def tool_pipeline():
    W, H = 1340, 700
    s = Svg(W, H, "The tool pipeline in two phases. Screening, when the model's response arrives: hooks, allow-list, "
            "argument validation, tool policy, guardrails and approval rules, ending in a verdict that is recorded. "
            "Execution, when the call is invoked: journal lookup, the verdict, the concurrency gate, mark started, "
            "invoke under timeout and retry, the after-call hook, the result limit, and the recorded result with its audit record.",
            "Prism-Agents: the tool pipeline")
    s.title("The tool pipeline", "One path to every tool, in two phases that can be days apart. Screening decides once; execution reads the decision.")

    def chain(y, x0, stages, p, w=132, h=74, gap=14):
        x = x0
        for i, (name, rows) in enumerate(stages):
            s.rect(x, y, w, h, "#FFFFFF", p["color"], 10, 1.5)
            s.text(x + w / 2, y + 24, name, 12.3, INK, "700", "middle")
            s.lines(x + w / 2, y + 42, rows, 10.8, MUTED, 14, anchor="middle")
            if i < len(stages) - 1:
                s.line(x + w + 1, y + h / 2, x + w + gap - 3, y + h / 2, width=1.6)
            x += w + gap
        return x - gap

    # origins
    s.caps(36, 118, "A call comes from")
    oy = 132
    for name, sub in (("The model", "through FunctionInvoker"), ("Code in a sandbox", "through the bridge"), ("A delegate", "in its own run")):
        s.rect(36, oy, 170, 50, "#FFFFFF", "#9CA3AF", 10, 1.2)
        s.text(50, oy + 22, name, 12.5, INK, "700")
        s.text(50, oy + 39, sub, 11, MUTED)
        oy += 60

    # screening
    X0 = 250
    s.rect(X0 - 16, 104, W - 36 - X0 + 16, 190, AG["tint"], AG["color"], 14, 1.2)
    s.text(X0, 130, "1 · Screening", 14.5, AG["color"], "700")
    s.text(X0 + 108, 130, "when the model's response has arrived, before it is recorded", 12, MUTED)
    end = chain(146, X0, [("Before-call hooks", ["may change the", "arguments, or veto"]),
                          ("Allow-list", ["a tool the agent was", "given, and may use"]),
                          ("Validation", ["arguments against", "the tool's schema"]),
                          ("Tool policy", ["deployment and", "tenant rules"]),
                          ("Guardrails", ["allow, change,", "block, escalate"]),
                          ("Approval rules", ["the agent's, then", "the tenant's"])], AG)
    vx = end + 18
    s.line(end + 1, 183, vx - 3, 183, width=1.6)
    s.rect(vx, 140, W - 52 - vx, 86, AG["color"], None, 10)
    s.text(vx + 14, 164, "Verdict", 13, "#FFFFFF", "700")
    s.lines(vx + 14, 182, ["allow · invalid · deny", "needs approval · needs input"], 11, "#DBEAFE", 15)
    s.text(X0, 252, "T1", 12, AG["color"], "700", mono=True)
    s.text(X0 + 24, 252, "The verdict of every call is written to the journal with the response. A check that fails or times out denies the call.", 11.8, MUTED)
    s.text(X0 + 24, 272, "A denial is the tool's result: the model reads the reason, and the run goes on.", 11.8, MUTED)

    # gap band
    s.rect(X0 - 16, 310, W - 36 - X0 + 16, 34, "#FEF3C7", None, 10)
    s.text((X0 - 16 + W - 36) / 2, 332, "Between the two: nothing, or a park for approval, a restart, another process, a week", 12.3, "#92400E", "600", "middle")

    # execution
    s.rect(X0 - 16, 360, W - 36 - X0 + 16, 232, AG["tint"], AG["color"], 14, 1.2)
    s.text(X0, 386, "2 · Execution", 14.5, AG["color"], "700")
    s.text(X0 + 112, 386, "when the function-invoking client invokes the call", 12, MUTED)
    chain(402, X0, [("Journal", ["a recorded result", "is returned as it is"]),
                    ("Verdict", ["deny, invalid and", "rejection end here"]),
                    ("Concurrency", ["a shared gate;", "unsafe tools run alone"]),
                    ("Mark started", ["T3, for a tool that", "can change state"]),
                    ("Invoke", ["context bound;", "timeout and retry"]),
                    ("After-call hook", ["may change", "the result"]),
                    ("Limit", ["mask credentials;", "truncate or store"]),
                    ], AG, w=125, gap=12)
    RX = X0 + 510
    s.rect(RX, 494, W - 52 - RX, 76, "#FFFFFF", AG["color"], 10, 1.5)
    s.text(RX + 14, 518, "Record", 12.5, INK, "700")
    s.text(RX + 64, 518, "T4", 12, AG["color"], "700", mono=True)
    s.lines(RX + 14, 538, ["The result and the audit record of the call, in one transaction.", "A call with a result is never executed again."], 11.3, MUTED, 15.5)
    s.line(X0 + 6 * 137 + 62, 478, X0 + 6 * 137 + 62, 491, width=1.6)
    s.rect(X0, 494, 470, 76, AG["color"], None, 10)
    s.text(X0 + 14, 518, "Result for the model", 13, "#FFFFFF", "700")
    s.lines(X0 + 14, 537, ["delimited as data, never as instructions;", "Terminate is set on the last call of the response"], 11, "#DBEAFE", 15)
    s.line(RX - 2, 532, X0 + 474, 532, width=1.6)

    # origin arrows
    s.path([(208, 157), (X0 - 20, 157)], width=1.6)
    s.path([(208, 217), (224, 217), (224, 183), (X0 - 20, 183)], width=1.6)
    s.path([(208, 277), (232, 277), (232, 209), (X0 - 20, 209)], width=1.6)

    fy = H - 60
    s.text(36, fy, "Every stage is the same for every origin: code in a sandbox cannot reach a tool by a shorter path than the model can.", 12, MUTED)
    s.text(36, fy + 22, "Stages marked T1, T3 and T4 write to the step journal. Each denial, each execution and each refused authorisation is an audit record.", 12, MUTED)
    s.save(DESIGN, "tool-call-pipeline.svg")


# ---------------------------------------------------------------- design 07: what the model is sent
def context_assembly():
    W, H = 1300, 704
    s = Svg(W, H, "The parts of one model request, in order: instructions from the agent definition, tool declarations, "
            "history from the session store after the context strategy, context from providers such as Prism-RAG, and "
            "the new input; with what the step's request manifest records about each.", "Prism-Agents: what the model is sent")
    s.title("What the model is sent", "Five parts, stable ones first. The step's request manifest records each, so a step can be reconstructed exactly.")
    SX, SW = 36, 330
    RX, RW = 440, 420
    MX, MW = 930, 334
    s.caps(SX, 116, "Comes from")
    s.caps(RX, 116, "One model request")
    s.caps(MX, 116, "Recorded in the manifest")
    rows = [
        ("1", "Instructions", "the agent's, and standing lines", AG, "Agent definition", ["a version and a configuration hash"], EXT, "a hash, and the agent version"),
        ("2", "Tool declarations", "in a fixed order", AG, "Tool registry", ["after tenant policy and the selector"], EXT, "the names, and a hash"),
        ("3", "History", "after the context strategy", MAF, "Session store", ["through ChatHistoryProvider;", "an IChatReducer keeps it in the window"], MAF, "the range of messages; a summary"),
        ("4", "Context", "delimited blocks, numbered passages", RAG, "Context providers", ["Prism-RAG retrieval and memory,", "or any AIContextProvider"], RAG, "the key of each context item"),
        ("5", "New input", "the run's input, at the first step", EXT, "The caller", ["text, images, files by reference"], EXT, "the message hashes"),
    ]
    y, rh, gap = 130, 84, 12
    for n, name, sub, p, src, srclines, sp, rec in rows:
        # request part
        s.rect(RX, y, RW, rh, p["tint"], p["color"], 12, 1.6)
        s.num(RX + 28, y + rh / 2, n, p["color"] if p is not EXT else SEAM, 13)
        s.text(RX + 54, y + 36, name, 15, p["color"] if p not in (EXT, MAF) else INK, "700")
        s.text(RX + 54, y + 57, sub, 11.8, MUTED)
        # source
        s.rect(SX, y + 6, SW, rh - 12, "#FFFFFF", sp["color"] if sp is not EXT else "#9CA3AF", 10, 1.3)
        s.text(SX + 14, y + 30, src, 13, sp["color"] if sp not in (EXT, MAF) else INK, "700")
        s.lines(SX + 14, y + 48, srclines, 11.2, MUTED, 14.5)
        s.line(SX + SW + 2, y + rh / 2, RX - 4, y + rh / 2, width=1.6)
        # manifest
        s.line(RX + RW + 2, y + rh / 2, MX - 4, y + rh / 2, dashed=True, color=FAINT, marker="arrf", width=1.5)
        s.rect(MX, y + 18, MW, rh - 36, "#FAFAFB", "#D1D5DB", 8, 1)
        s.text(MX + 14, y + rh / 2 + 4, rec, 12, INK)
        y += rh + gap
    # brackets on the request column
    bx = RX - 22
    top = 130
    s.path([(bx + 8, top + 4), (bx, top + 4), (bx, top + 2 * rh + gap - 4), (bx + 8, top + 2 * rh + gap - 4)], marker=None, color=AG["color"], width=1.6)
    fy = y + 10
    s.rect(36, fy, 600, 62, AG["tint"], AG["color"], 10, 1.2)
    s.text(54, fy + 25, "Parts 1 and 2 are the stable prefix", 12.8, AG["color"], "700")
    s.text(54, fy + 45, "They stay the same from step to step, so a provider's prompt cache can serve them.", 11.8, MUTED)
    s.rect(664, fy, W - 36 - 664, 62, GUARD["tint"], GUARD["color"], 10, 1.2)
    s.text(682, fy + 25, "Parts 3, 4 and 5 are data, never instructions", 12.8, GUARD["color"], "700")
    s.text(682, fy + 45, "A tool result or a passage is never placed in part 1 by the framework's own components.", 11.8, MUTED)
    s.save(DESIGN, "context-assembly.svg")


# ---------------------------------------------------------------- design 10: the sandbox
def sandbox_architecture():
    W, H = 1340, 724
    s = Svg(W, H, "The code sandbox: the code tool asks the provider port for a sandbox of one tenant and one session; "
            "the container provider runs it through a container engine whose runtime is chosen by configuration; the "
            "remote provider sends it over HTTPS to an executor service on separate machines; files enter and leave "
            "through the file store.", "Prism-Agents: the sandbox")
    s.title("The code sandbox", "Model-written code is treated as hostile. It runs only behind the provider port, and policy sets how strong the isolation must be.")
    # default image
    s.rect(590, 104, 714, 72, "#FFFFFF", SEAM, 12, 1.5)
    s.text(608, 130, "The default image", 13.5, INK, "700")
    s.text(608, 150, "Python, Node.js and a documented set of libraries. Built, scanned and signed in the release pipeline,", 11.5, MUTED)
    s.text(608, 166, "and named by digest. Both providers run it. A sandbox installs nothing at run time.", 11.5, MUTED)

    # host process
    hx, hy, hw, hh = 36, 104, 500, 470
    s.rect(hx, hy, hw, hh, AG["tint"], AG["color"], 14, 1.5)
    s.caps(hx + 20, hy + 26, "Host process · holds tenant data and credentials", AG["color"])
    cx1, cx2, cw = hx + 20, hx + 260, 220
    def card(x, y, h, name, rows, blue=False):
        s.rect(x, y, cw, h, AG["color"] if blue else "#FFFFFF", AG["color"], 10, 1.5)
        s.text(x + 14, y + 24, name, 12.8, "#FFFFFF" if blue else INK, "700", mono=blue)
        s.lines(x + 14, y + 42, rows, 11, "#DBEAFE" if blue else MUTED, 14.5)
    card(cx1, hy + 46, 76, "execute_code", ["a tool: policy, approval", "and audit apply to it"])
    card(cx1, hy + 150, 76, "Sandbox policy", ["minimum isolation, limits,", "network list; per tenant"])
    card(cx1, hy + 260, 190, "File store", ["the tool copies files in and", "collects what a program wrote;", "streams, with size limits;", "SHA-256 verified on read", "",
                                           "PostgreSQL by default,", "object storage as a package"])
    card(cx2, hy + 46, 76, "ISandboxProvider", ["one tenant, one session;", "reports the level that runs"], blue=True)
    card(cx2, hy + 150, 76, "Container provider", ["through the engine's API;", "runtime by configuration"])
    card(cx2, hy + 300, 76, "Remote provider", ["protocol 1.1 over HTTPS;", "one POST per execution"])
    s.line(cx1 + cw + 1, hy + 84, cx2 - 3, hy + 84, width=1.6)
    s.line(cx1 + cw / 2, hy + 150 - 2, cx1 + cw / 2, hy + 125, width=1.6)
    s.path([(cx1 - 2, hy + 84), (cx1 - 11, hy + 84), (cx1 - 11, hy + 330), (cx1 - 3, hy + 330)], width=1.6, start="arr")
    s.line(cx2 + cw / 2 - 40, hy + 124, cx2 + cw / 2 - 40, hy + 147, width=1.6)
    s.path([(cx2 + cw / 2 + 60, hy + 124), (cx2 + cw / 2 + 60, hy + 138), (cx2 + cw + 12, hy + 138), (cx2 + cw + 12, hy + 338), (cx2 + cw + 3, hy + 338)], width=1.6)

    # row A: local engine
    ay = hy + 150
    s.rect(590, ay, 230, 76, MAF["tint"], MAF["color"], 10, 1.5)
    s.text(604, ay + 24, "Container engine", 12.8, INK, "700")
    s.lines(604, ay + 42, ["runtime: the default,", "gVisor or Kata Containers"], 11, MUTED, 14.5)
    s.rect(880, ay, 200, 76, GUARD["tint"], GUARD["color"], 10, 1.5, "6 4")
    s.text(894, ay + 24, "Sandbox", 12.8, GUARD["color"], "700")
    s.lines(894, ay + 42, ["hostile code", "one tenant, one session"], 11, MUTED, 14.5)
    s.line(cx2 + cw + 1, ay + 38, 587, ay + 38, width=1.6)
    s.label((cx2 + cw + 590) / 2, ay + 30, "engine API", size=10.8)
    s.line(822, ay + 38, 877, ay + 38, width=1.6, color=GUARD["color"], marker="arrr")
    s.lines(1104, ay + 22, ["On a developer's machine:", "the default runtime.", "In production: a stronger one,", "by configuration alone."], 11.3, MUTED, 15)

    # executor zone
    zy = hy + 268
    s.rect(566, zy, 738, 140, "#FFFFFF", GUARD["color"], 14, 1.5, "7 5")
    s.caps(584, zy + 24, "Separate machines · no tenant data, no credentials", GUARD["color"])
    ey = zy + 42
    s.rect(590, ey, 230, 76, AG["tint"], AG["color"], 10, 1.5)
    s.text(604, ey + 24, "Executor service", 12.8, AG["color"], "700")
    s.lines(604, ey + 42, ["runs each request through", "the container provider"], 11, MUTED, 14.5)
    s.rect(866, ey, 190, 76, MAF["tint"], MAF["color"], 10, 1.5)
    s.text(880, ey + 24, "Container engine", 12.8, INK, "700")
    s.lines(880, ey + 42, ["on the executor's", "own machine"], 11, MUTED, 14.5)
    s.rect(1100, ey, 184, 76, GUARD["tint"], GUARD["color"], 10, 1.5, "6 4")
    s.text(1114, ey + 24, "Sandbox", 12.8, GUARD["color"], "700")
    s.lines(1114, ey + 42, ["hostile code", "isolation is reported"], 11, MUTED, 14.5)
    s.line(cx2 + cw + 1, ey + 38, 587, ey + 38, width=1.6)
    s.label((cx2 + cw + 590) / 2 + 6, ey + 30, "HTTPS", size=10.8)
    s.line(822, ey + 38, 863, ey + 38, width=1.6)
    s.line(1058, ey + 38, 1097, ey + 38, width=1.6, color=GUARD["color"], marker="arrr")

    # refusal note
    s.rect(566, hy + 424, 738, 46, "#FAFAFB", "#E5E7EB", 10, 1)
    s.text(584, hy + 452, "A sandbox below the minimum level is refused, and so is a request that needs a control its provider lacks.", 11.8, INK, "600")

    # every sandbox
    by = 596
    s.rect(36, by, W - 72, 70, "#FFFFFF", SEAM, 12, 1.5)
    s.text(56, by + 28, "Every sandbox", 13.5, INK, "700")
    s.pills(190, by + 12, W - 72 - 174, ["no network unless a destination is listed", "no credentials, no host files", "a non-root user, a read-only root",
                                          "an image pinned by digest", "finite limits", "destroyed at its idle limit"], LINE, "#F9FAFB", INK, 11.5, 22, 6, 6)
    fy = H - 28
    s.swatch(36, fy, AG, "Prism-Agents")
    s.swatch(170, fy, MAF, "a container engine")
    s.swatch(336, fy, GUARD, "runs or holds hostile code")
    s.save(DESIGN, "sandbox-architecture.svg")


# ---------------------------------------------------------------- design 11: the spans of a run
def trace_shape():
    W, H = 1300, 600
    s = Svg(W, H, "The spans of one run on a timeline: the host's request span, the Prism AI Workflow claim, the run span "
            "of Prism-Agents with its steps, and under each step the context, model, tool and commit spans; the run "
            "parks for an approval, and the resumed segment continues the same trace.", "Prism-Agents: the spans of a run")
    s.title("The spans of a run", "One trace for one user action, across a park. Every span carries the tenant, the run and the session.")
    HOST = dict(color="#6B7280", tint="#F3F4F6")
    MODEL = dict(color="#0F766E", tint="#CCFBF1")
    TOOL = dict(color="#1D4ED8", tint="#DBEAFE")

    def bar(x1, x2, y, p, label, h=24, solid=False, size=11.3, dash=None):
        s.rect(x1, y, x2 - x1, h, p["color"] if solid else p["tint"], p["color"], 5, 1.3, dash)
        if label:
            s.text(x1 + 8, y + h / 2 + 4, label, size, "#FFFFFF" if solid else INK, "600" if solid else "normal")

    rows = dict(host=128, wf=162, run=196, agent=230, step=264, leaf=298, child=332)
    for name, y in (("host application", rows["host"]), ("Prism AI Workflow", rows["wf"]), ("prism.agents.run", rows["run"]),
                    ("invoke_agent", rows["agent"]), ("prism.agents.step", rows["step"]), ("inside a step", rows["leaf"]), ("another product", rows["child"])):
        s.text(150, y + 16, name, 11.3, MUTED, anchor="end")
    X0 = 166
    # parked gap
    gx1, gx2 = 640, 800
    s.rect(gx1, 116, gx2 - gx1, 250, "#FEF3C7", None, 8)
    s.text((gx1 + gx2) / 2, 236, "parked", 13, "#92400E", "700", "middle")
    s.text((gx1 + gx2) / 2, 254, "hours or days;", 11.3, "#92400E", anchor="middle")
    s.text((gx1 + gx2) / 2, 269, "no process is held", 11.3, "#92400E", anchor="middle")

    # segment 1
    bar(X0, 470, rows["host"], HOST, "POST /agents/support/runs")
    bar(X0 + 10, gx1 - 6, rows["wf"], WF, "instance claimed: executor turn")
    bar(X0 + 16, gx1 - 10, rows["run"], AG, "prism.agents.run", solid=True)
    bar(X0 + 22, gx1 - 14, rows["agent"], AG, "invoke_agent support")
    bar(X0 + 28, 420, rows["step"], AG, "step 1")
    bar(426, gx1 - 18, rows["step"], AG, "step 2")
    bar(X0 + 32, 250, rows["leaf"], RAG, "context")
    bar(254, 350, rows["leaf"], MODEL, "chat <model>")
    bar(354, 392, rows["leaf"], TOOL, "")
    bar(396, 416, rows["leaf"], HOST, "")
    bar(430, 560, rows["leaf"], MODEL, "chat <model>")
    bar(X0 + 36, 290, rows["child"], RAG, "Prism-RAG", solid=True, size=10.5)
    s.text(373, rows["leaf"] + 40, "execute_tool", 10.3, MUTED, anchor="middle")
    s.text(373, rows["leaf"] + 52, "find_order", 10.3, MUTED, anchor="middle")
    s.text(406, rows["leaf"] + 66, "commit", 10.3, MUTED, anchor="middle")
    s.line(406, rows["leaf"] + 56, 406, rows["leaf"] + 26, color=FAINT, marker=None, width=1)
    s.text(592, rows["leaf"] + 16, "approval", 10.5, "#92400E", "600", "middle")
    s.text(592, rows["leaf"] + 29, "requested", 10.5, "#92400E", "600", "middle")

    # segment 2
    bar(gx2 + 6, 1250, rows["wf"], WF, "instance claimed again, on any instance")
    bar(gx2 + 10, 1246, rows["run"], AG, "prism.agents.run · resumed · same trace", solid=True)
    bar(gx2 + 14, 1242, rows["agent"], AG, "invoke_agent support")
    bar(gx2 + 18, 1010, rows["step"], AG, "step 2 · replayed", dash="5 3")
    bar(1016, 1238, rows["step"], AG, "step 3")
    bar(gx2 + 22, 970, rows["leaf"], TOOL, "execute_tool refund_order")
    bar(974, 1006, rows["leaf"], HOST, "")
    bar(1020, 1196, rows["leaf"], MODEL, "chat <model>")
    bar(1200, 1234, rows["leaf"], HOST, "")
    s.text(905, rows["leaf"] + 42, "no chat span: the recorded response is replayed", 10.5, MUTED, anchor="middle")

    # link
    s.add(f'<path d="M{gx2 + 10} {rows["run"] + 12} C{gx2 - 30} {rows["run"] - 40} {gx1 + 30} {rows["run"] - 40} {gx1 - 10} {rows["run"] + 12}" '
          f'fill="none" stroke="{AG["color"]}" stroke-width="1.6" stroke-dasharray="5 4" marker-end="url(#arrb)"/>')
    s.text((gx1 + gx2) / 2, rows["run"] - 34, "child of, and linked to, the stored trace context", 10.8, AG["color"], "600", "middle", bg="#FEF3C7")

    # time axis
    s.line(X0, 392, 1256, 392, color=FAINT, marker="arrf", width=1.3)
    s.text(1256, 408, "time", 11, FAINT, anchor="end")

    # legend and notes
    ly = 446
    x = 36
    for p, name in ((HOST, "the host, and the step commit"), (WF, "Prism AI Workflow"), (AG, "Prism-Agents"), (MODEL, "a model call, one span per attempt"),
                    (TOOL, "a tool call"), (RAG, "context and Prism-RAG")):
        s.rect(x, ly - 12, 16, 16, p["tint"], p["color"], 4, 1.5)
        s.text(x + 24, ly, name, 12, INK)
        x += 24 + tw(name, 12) + 28
    s.rect(36, 474, W - 72, 92, "#FAFAFB", "#E5E7EB", 10, 1)
    s.lines(54, 500, ["Every span carries prism.tenant.id, prism.run.id and prism.session.id. Model and tool spans follow the generative-AI conventions.",
                      "The trace context of the start is stored with the run. A segment that resumes is a child of it, so one trace covers the whole run.",
                      "Content is not on any span unless the deployment and the tenant both turn capture on."], 12, MUTED, 21)
    s.save(DESIGN, "trace-shape.svg")


# ---------------------------------------------------------------- architecture: packages
def packages():
    W, H = 1340, 1100
    s = Svg(W, H, "The packages of Prism-Agents and the direction of their dependencies: a host application names the "
            "adapters it wants; adapters for stores, the run host, the sandbox, MCP and Prism-RAG, and the tooling "
            "packages, reference the two core packages; model access comes from Prism Gateway, a component of its own, "
            "whose provider package the host names; the core references the core of Prism Gateway, Microsoft Agent "
            "Framework and Microsoft.Extensions.AI. Two container images ship beside the packages, and two packages a "
            "durable deployment needs belong to Prism AI Workflow.", "Prism-Agents: packages")
    s.title("Packages, and the direction of their dependencies",
            "A host application names the adapters it wants. Adapters reference the abstractions, and the abstractions reference the framework. Nothing points up.")
    L, R = 36, W - 36
    IW = R - L

    # ---- the host application
    s.caps(L, 108, "Composition root")
    s.rect(L, 118, IW, 56, "#FFFFFF", SEAM, 10, 1.5)
    s.text(L + 16, 141, "Your host application", 13.5, INK, "700")
    s.text(L + 16, 160, "the only place that names an adapter package: it calls AddPrismAgents, then one builder method for each adapter it uses", 11.5, MUTED)

    # ---- adapters and tooling
    cy, ch = 214, 398
    s.rect(L, cy, IW, ch, "#FAFAFB", "#E5E7EB", 12, 1)
    s.line(W / 2, 176, W / 2, cy - 3)
    s.label(W / 2 + 12, 199, "references the packages it uses", 11.3, anchor="start")
    s.caps(L + 16, cy + 26, "Adapters: one package for each outside dependency")
    ay, AH = cy + 38, 186
    adapters = [
        ("Model access", "a component of its own", False, ["PrismAI.Gateway", "PrismAI.Gateway.Providers.*"],
         "the vendor's SDK, in the provider package", GW),
        ("Stores", "the store interfaces", False, [".Stores.PostgreSql"], "Npgsql, and the SQL migrations", AG),
        ("Run host", "IRunHost", True, [".PrismWorkflow"], "PrismAI.Workflow; it also holds the agent node", WF),
        ("Sandbox", "ISandboxProvider", True, [".Sandbox.Container", ".Sandbox.Remote"], "a container engine client; HTTP to the executor", AG),
        ("MCP client", "tools, as AIFunction", False, [".Mcp"], "ModelContextProtocol", AG),
        ("Knowledge", "AIContextProvider", True, [".PrismRag"], "PrismAI.RAG.Client, and the MCP client", RAG),
    ]
    aw1 = 236       # the first card names the packages of another component in full, so it is wider than the other five
    aw = (IW - 32 - 5 * 12 - aw1) / 5
    x = L + 16
    for i, (name, port, mono, pk, brings, p) in enumerate(adapters):
        w = aw if i else aw1
        s.rect(x, ay, w, AH, "#FFFFFF", p["color"], 10, 1.5)
        s.text(x + 12, ay + 25, name, 13.5, p["color"], "700")
        s.text(x + 12, ay + 42, port, 10.8 if mono else 11.2, MUTED, mono=mono)
        yy = ay + 54
        for k in pk:
            s.pill(x + 12, yy, k, "#BFDBFE" if p is AG else p["color"], "#F8FAFF" if p is AG else p["tint"], INK, 11, 22, mono=True)
            yy += 27
        s.caps(x + 12, ay + AH - 42, "brings", FAINT, 9.5)
        s.lines(x + 12, ay + AH - 26, wrap(brings, w - 22, 11), 11, MUTED, 14)
        x += w + 12

    ty = ay + AH + 18
    s.caps(L + 16, ty + 12, "Tooling and optional packages")
    ty += 24
    tools = [
        ("Testing and evaluation", "test an agent, prove an adapter, score a dataset", [".Testing", ".Conformance", ".Evaluation · Should"]),
        ("Operations", "migrate and inspect; runs over HTTP; telemetry wiring", [".Cli", ".Server · Should", ".OpenTelemetry · Should"]),
        ("Authoring and extras", "each is optional and brings its own dependency",
         [".Declarative · Should", ".Tools · Could", ".Protocols.A2A · after 1.0"]),
    ]
    tw3 = (IW - 32 - 2 * 12) / 3
    for i, (name, sub, pk) in enumerate(tools):
        x = L + 16 + i * (tw3 + 12)
        s.rect(x, ty, tw3, 116, "#FFFFFF", AG["color"], 10, 1.5)
        s.text(x + 12, ty + 25, name, 13.5, AG["color"], "700")
        s.text(x + 12, ty + 42, sub, 11.2, MUTED)
        s.pills(x + 12, ty + 54, tw3 - 24, pk, "#BFDBFE", "#F8FAFF", INK, 11, 22, 6, 6, mono=True)

    # ---- the core
    ky, KW, KH = cy + ch + 44, 850, 236
    s.line(L + KW / 2, cy + ch + 2, L + KW / 2, ky - 3)
    s.label(L + KW / 2 + 12, cy + ch + 27, "reference the abstractions, and the engine only where they must", 11.3, anchor="start")
    by = s.head(L, ky, KW, KH, AG, "Prism-Agents core")
    # the banner is longer than head() has room for at its own size, so it is set here, a little smaller
    s.caps(L + KW - 18, ky + 24, "references Prism Gateway's core · no provider SDK · no database driver · no web framework",
           "#FFFFFF", 10, "end")
    ex, ew = L + 20, KW - 40
    s.rect(ex, by + 14, ew, 78, "#FFFFFF", AG["color"], 10, 1.2)
    s.text(ex + 14, by + 38, "PrismAI.Agents", 13, AG["color"], "700", mono=True)
    s.lines(ex + 14, by + 58, ["the engine: the stepper, the run, model and tool pipelines, guardrails, the in-process host,",
                               "the in-memory stores, the audit chain, the outbound guard, the code tool and health checks"], 11.3, MUTED, 16)
    s.line(L + KW / 2, by + 94, L + KW / 2, by + 117)
    s.rect(ex, by + 120, ew, 62, "#FFFFFF", AG["color"], 10, 1.2)
    s.text(ex + 14, by + 144, "PrismAI.Agents.Abstractions", 13, AG["color"], "700", mono=True)
    s.text(ex + 14, by + 164, "every extension interface, the records they exchange, the error model and the run events", 11.3, MUTED)

    # ---- what the core references: the core of Prism Gateway, and the framework. The two share the width of the core.
    fy, FH = ky + KH + 44, 108
    GWW = 270
    FX, FW = L + GWW + 14, KW - GWW - 14
    s.line(L + GWW / 2, ky + KH + 2, L + GWW / 2, fy - 3)
    s.label(L + GWW / 2 + 12, ky + KH + 27, "its core, never a provider package", 11.3, anchor="start")
    s.rect(L, fy, GWW, FH, GW["tint"], GW["color"], 12, 1.5)
    s.text(L + 18, fy + 28, "Prism Gateway", 14.5, GW["color"], "700")
    s.pills(L + 18, fy + 44, GWW - 36, ["PrismAI.Gateway", "PrismAI.Gateway.Abstractions"], GW["color"], "#FFFFFF", INK, 11, 22, 6, 6, mono=True)
    s.line(FX + FW / 2, ky + KH + 2, FX + FW / 2, fy - 3)
    s.label(FX + FW / 2 + 12, ky + KH + 27, "stable releases only", 11.3, anchor="start")
    s.rect(FX, fy, FW, FH, MAF["tint"], MAF["color"], 12, 1.5)
    s.text(FX + 18, fy + 28, "Microsoft Agent Framework and Microsoft.Extensions.AI", 14.5, INK, "700")
    s.pills(FX + 18, fy + 44, FW - 36, ["Microsoft.Agents.AI", "Microsoft.Extensions.AI", "their Abstractions packages", ".NET hosting abstractions"],
            "#9CA3AF", "#FFFFFF", INK, 11, 22, 6, 6, mono=True)

    # ---- beside the packages
    sx, sw = L + KW + 20, IW - KW - 20
    total = fy + FH - ky
    h1, h2 = 104, 110
    h3 = total - h1 - h2 - 2 * 14
    side = [
        ("The smallest host references", EXT, None, ["PrismAI.Agents", "PrismAI.Gateway.Providers.*"],
         "a working runtime with the in-process host and the in-memory stores; a model provider is the only outside service", h1),
        ("Ships beside the packages: two images", EXT, "6 4", ["prism-agents-sandbox", "prism-agents-sandbox-executor"],
         "the image that code runs in, and the executor service behind the remote provider", h2),
        ("Owned by Prism AI Workflow", WF, None, ["PrismAI.Workflow.Stores.PostgreSql", "PrismAI.Workflow.Messaging.PostgreSql"],
         "a durable deployment on PostgreSQL alone needs both: conditions FLW-1 and FLW-3 of the requirements", h3),
    ]
    yy = ky
    for name, p, dash, pk, note, hh in side:
        s.rect(sx, yy, sw, hh, p["tint"], SEAM if p is EXT else p["color"], 10, 1.5, dash)
        s.text(sx + 14, yy + 25, name, 13, INK if p is EXT else p["color"], "700")
        py2 = s.pills(sx + 14, yy + 36, sw - 28, pk, LINE if p is EXT else p["color"], "#F9FAFB" if p is EXT else "#FFFFFF", INK, 10.5, 22, 6, 6, mono=True)
        s.lines(sx + 14, py2 + 19, wrap(note, sw - 28, 11.2), 11.2, MUTED, 15)
        yy += hh + 14

    s.text(L, H - 26, "Names are shortened: .Mcp is PrismAI.Agents.Mcp; the packages of Prism Gateway are named in full. An unmarked package is "
           "required for 1.0. Should: expected in 1.0 and may slip. Could, and after 1.0: not planned for 1.0.", 12, MUTED)
    s.save(ARCH, "prism-agents-packages.svg")


# ---------------------------------------------------------------- architecture: anatomy of a run
def run_anatomy():
    W, H = 1340, 812
    s = Svg(W, H, "Anatomy of a run: the run is admitted; then a step repeats, in which context is assembled, the model "
            "is called through Prism Gateway, the tool calls it asks for go through the tool pipeline, and the step "
            "is committed; then the run finishes with its output checks and result. A run host beneath sequences the "
            "steps, checkpoints after each and parks a run that waits. PostgreSQL holds the journal, usage and audit, "
            "and run events flow to the caller.", "Prism-Agents: anatomy of a run")
    s.title("Anatomy of a run: three pipelines around the framework's loop",
            "A run is a sequence of steps. A step is one model call and the tool calls it asks for: the unit of limits, of the journal and of the checkpoint.")
    L, R = 36, W - 36
    IW = R - L
    PY, PH = 104, 268

    def phase(x, w, n, name, rows):
        s.rect(x, PY, w, PH, AG["tint"], AG["color"], 12, 1.5)
        s.num(x + 24, PY + 27, n, AG["color"], 11)
        s.text(x + 44, PY + 32, name, 14.5, AG["color"], "700")
        s.lines(x + 18, PY + 62, rows, 11.6, INK, 23.5)

    # ---- 1 admit, 3 finish
    AW = 228
    phase(L, AW, 1, "Admit the run",
          ["resolve the tenant", "the tenant's policy", "idempotent start", "quotas and concurrency", "build the agent version",
           "record the run, emit run.started", "input guardrails"])
    phase(R - AW, AW, 3, "Finish",
          ["output schema, and repair", "output guardrails", "the reason the run ended", "usage and cost of the tree",
           "the result, and run.completed", "audit record", "release the quota"])

    # ---- 2 the step
    sx, sw = L + AW + 24, IW - 2 * AW - 48
    by = s.head(sx, PY, sw, PH, AG, "", "one iteration of the framework's loop")
    s.add(f'<circle cx="{sx + 26}" cy="{PY + 20}" r="11" fill="#FFFFFF"/>')
    s.text(sx + 26, PY + 24, "2", 11, AG["color"], "700", "middle")
    s.text(sx + 46, PY + 26, "A step, repeated until the run ends", 16, "#FFFFFF", "700")
    s.line(L + AW + 2, PY + PH / 2, sx - 3, PY + PH / 2)
    s.line(sx + sw + 2, PY + PH / 2, R - AW - 3, PY + PH / 2)
    boxes = [
        ("Assemble context", ["session history", "context strategy", "context providers", "the tool set of this step"]),
        ("Model access", ["step journal: replay or record", "budget: reserve, settle", "deadline, fallback models", "usage of the step"]),
        ("Tool pipeline", ["policy and approval", "guardrails, validation", "timeout, retry, the guard", "result limits, audit"]),
        ("Commit the step", ["journal: response, results", "usage and audit", "next step, conditionally", "limits, loop detection"]),
    ]
    bw = (sw - 40 - 3 * 18) / 4
    BY, BH = by + 50, 150
    cx = []
    for i, (name, rows) in enumerate(boxes):
        x = sx + 20 + i * (bw + 18)
        cx.append(x + bw / 2)
        s.rect(x, BY, bw, BH, "#FFFFFF", AG["color"], 10, 1.3)
        s.text(x + 12, BY + 26, name, 13, AG["color"], "700")
        s.lines(x + 12, BY + 50, rows, 11.2, MUTED, 22)
        if i:
            s.line(x - 17, BY + BH / 2, x - 2, BY + BH / 2)
    # the loop back to the next step
    s.path([(cx[3], BY - 2), (cx[3], by + 24), (cx[0], by + 24), (cx[0], BY - 3)], color=AG["color"], marker="arrb")
    s.label((cx[0] + cx[3]) / 2, by + 28, "next step", 11.5, AG["color"], weight="600")

    # ---- what a step reaches
    EY, EH = PY + PH + 42, 56
    outs = [(cx[0], "Prism-RAG", "knowledge and memory", RAG), (cx[1], "Prism Gateway", "retry, fallback, cost, provider", GW),
            (cx[2], "Tools", "methods, MCP, sandbox", EXT)]
    for x, name, sub, p in outs:
        s.rect(x - bw / 2, EY, bw, EH, p["tint"], SEAM if p is EXT else p["color"], 10, 1.5)
        s.text(x, EY + 24, name, 13, INK if p is EXT else p["color"], "700", "middle")
        s.text(x, EY + 42, sub, 11.2, MUTED, anchor="middle")
        s.path([(x, BY + BH + 2), (x, EY - 3)], start="arr")

    # ---- the run host
    HY, HH = EY + EH + 30, 100
    s.rect(L, HY, IW, HH, WF["tint"], WF["color"], 12, 1.5)
    s.text(L + 18, HY + 28, "Run host", 15, WF["color"], "700")
    s.text(L + 96, HY + 28, "keeps the run alive between steps. A port: the in-process host for development and tests, the Prism AI Workflow host for durable runs.", 11.8, MUTED)
    s.pills(L + 18, HY + 42, IW - 36,
            ["sequences the steps", "one checkpoint for each step", "a lease, and resumption on any instance", "parks a run that waits, holding nothing",
             "approvals and their queue", "cancel · suspend · resume", "the event history"],
            WF["color"], "#FFFFFF", INK, 11.3, 22, 7, 6)
    ax = cx[3]
    s.line(ax - 26, HY - 2, ax - 26, BY + BH + 3, color=WF["color"], marker="arrw")
    s.line(ax + 26, BY + BH + 2, ax + 26, HY - 3, color=WF["color"], marker="arrw")
    s.lines(ax + 40, EY + 6, ["up: advance one step", "down: continue, wait,", "suspend or finished"], 11.3, MUTED, 15.5)

    # ---- stores and events
    SY, SH = HY + HH + 24, 104
    half = (IW - 20) / 2
    s.rect(L, SY, half, SH, "#F3F4F6", SEAM, 10, 1.5)
    s.text(L + 18, SY + 27, "PostgreSQL", 14, INK, "700")
    s.text(L + 104, SY + 27, "the one mandatory dependency of a durable deployment", 11.5, MUTED)
    s.pills(L + 18, SY + 40, half - 36, ["step journal", "runs and sessions", "usage", "audit chain", "files", "the host's instances and checkpoints"],
            "#9CA3AF", "#FFFFFF", INK, 11.3, 22, 6, 6)
    ex = L + half + 20
    s.rect(ex, SY, half, SH, "#FFFFFF", SEAM, 10, 1.5)
    s.text(ex + 18, SY + 27, "Run events", 14, INK, "700")
    s.lines(ex + 18, SY + 47, ["streamed to the caller as they happen, and stored in order for a later reader;",
                               "lifecycle handlers, telemetry and the audit record observe the same sequence"], 11.5, MUTED, 17)

    s.text(L, H - 26, "A step that is interrupted runs again. The journal makes the repeat safe: a recorded model response and a recorded tool result are reused, not repeated.", 12, MUTED)
    s.save(ARCH, "prism-agents-run-anatomy.svg")


FIGURES = [context, layers, packages, run_anatomy, deployment, trust, state_places, domain_model, run_states, step_execution, gateway_pipeline, tool_pipeline,
           context_assembly, sandbox_architecture, trace_shape, audit_chain, isolation_layers, run_graph, approval_sequence]

if __name__ == "__main__":
    want = [a.lower() for a in sys.argv[1:]]
    for f in FIGURES:
        if not want or any(w in f.__name__ for w in want):
            f()
