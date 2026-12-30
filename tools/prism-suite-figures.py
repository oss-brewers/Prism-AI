"""Generates figures 2 to 4 of prism-suite-architecture.md, in the style of figure 1.

Run:  python tools/prism-suite-figures.py   (from any folder)
Writes, into design/architecture/images, prism-suite-request.svg (section 5), prism-suite-minimal-profile.svg (section 7.1)
and prism-suite-lineage.svg (section 8.5), and for prism-suite-simplification-plan.md,
prism-suite-plan-order.svg (section 9). Edit the content here rather than the SVG files.
"""
from pathlib import Path
from xml.sax.saxutils import escape

OUT_DIR = Path(__file__).resolve().parent.parent / "design" / "architecture" / "images"

FONT = "Segoe UI, -apple-system, Helvetica, Arial, sans-serif"
INK, MUTED, FAINT, LINE = "#111827", "#4B5563", "#6B7280", "#D1D5DB"
SEAM = "#374151"
RAG = dict(name="Prism-RAG", color="#6D28D9", tint="#F5F3FF")
AG = dict(name="Prism-Agents", color="#1D4ED8", tint="#EFF6FF")
WF = dict(name="Prism AI Workflow", color="#B45309", tint="#FFFBEB")
GW = dict(name="Prism Gateway", color="#0F766E", tint="#F0FDFA")
ST = dict(name="Prism AI Studio", color="#BE185D", tint="#FDF2F8")
GRAY = dict(name="", color="#4B5563", tint="#F3F4F6")


def tw(s, size=12):
    narrow = sum(1 for c in s if c in "ilI.,:;'|· ()")
    wide = sum(1 for c in s if c in "MWmw")
    return size * (0.56 * (len(s) - narrow - wide) + 0.30 * narrow + 0.82 * wide)


class Svg:
    def __init__(self, w, h, label):
        self.w, self.h, self.o = w, h, []
        self.add(f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {w} {h}" width="{w}" height="{h}" '
                 f'font-family="{FONT}" role="img" aria-label="{escape(label)}">')
        self.add('<defs>' + ''.join(
            f'<marker id="{i}" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" '
            f'orient="auto-start-reverse"><path d="M0 0L10 5L0 10z" fill="{c}"/></marker>'
            for i, c in (("arr", SEAM), ("arrf", FAINT))) + '</defs>')
        self.add(f'<rect x="0" y="0" width="{w}" height="{h}" rx="18" fill="#FFFFFF" stroke="#E5E7EB"/>')

    def add(self, s):
        self.o.append(s)

    def text(self, x, y, s, size=12, fill=INK, weight="normal", anchor="start", style="", bg=None):
        if bg:
            w = tw(s, size) + 10
            x0 = x - w / 2 if anchor == "middle" else (x - w + 5 if anchor == "end" else x - 5)
            self.add(f'<rect x="{x0:.1f}" y="{y - size:.1f}" width="{w:.1f}" height="{size + 6:.1f}" rx="3" fill="{bg}"/>')
        st = f' font-style="{style}"' if style else ""
        self.add(f'<text x="{x:.1f}" y="{y:.1f}" font-size="{size}" fill="{fill}" font-weight="{weight}" '
                 f'text-anchor="{anchor}"{st}>{escape(s)}</text>')

    def title(self, t, sub):
        self.text(36, 46, t, 22, INK, "700")
        self.text(36, 70, sub, 13.5, MUTED)

    def line(self, x1, y1, x2, y2, dashed=False, color=SEAM, marker="arr", width=2):
        d = ' stroke-dasharray="7 5"' if dashed else ""
        m = f' marker-end="url(#{marker})"' if marker else ""
        self.add(f'<line x1="{x1:.1f}" y1="{y1:.1f}" x2="{x2:.1f}" y2="{y2:.1f}" stroke="{color}" '
                 f'stroke-width="{width}"{d}{m}/>')

    def person(self, cx, cy, color):
        self.add(f'<circle cx="{cx}" cy="{cy - 6}" r="6" fill="none" stroke="{color}" stroke-width="2"/>')
        self.add(f'<path d="M{cx - 10} {cy + 12} q0 -10 10 -10 q10 0 10 10" fill="none" stroke="{color}" stroke-width="2"/>')

    def save(self, name):
        self.add('</svg>')
        path = OUT_DIR / name
        open(path, "w", encoding="utf-8").write("\n".join(self.o) + "\n")
        print("wrote", path)


# ---------------------------------------------------------------- figure 2: a request, end to end
def request():
    lanes = [("Employee", GRAY, True), ("Prism AI Studio", ST, False), ("Prism-Agents", AG, False),
             ("Prism AI Workflow", WF, False), ("Prism-RAG", RAG, False), ("Prism Gateway", GW, False),
             ("Model provider", GRAY, False), ("Approver", GRAY, True)]
    U, S_, A, F, R, G, M, P = range(8)
    X = [96 + i * 172 for i in range(8)]
    W = X[-1] + 96
    steps = [
        (U, S_, "Ask in a chat app", False),
        (S_, A, "Run the published agent, as the user", False),
        (A, F, "Start an instance with the run id and tenant", False),
        (A, R, "Retrieve, as the user", False),
        (R, A, "Passages with their sources", True),
        (A, G, "Model call for the tenant and step", False),
        (G, M, "Within quota, by the route", False),
        (M, G, "Asks for a tool call", True),
        (G, A, "Response, with usage and cost", True),
        (A, F, "This call needs approval", False),
        (F, S_, "Parked; the approval is in the inbox", True),
        (P, S_, "Approve in Studio's inbox", False),
        (S_, F, "Decide, through the approval service", False),
        (F, A, "Resume from the checkpoint", False),
        (A, A, "Run the tool and record its result", False),
        (A, G, "Model call with the result", False),
        (G, M, "Retried or failed over if needed", False),
        (M, G, "Answer", True),
        (G, A, "Answer, with usage and cost", True),
        (A, S_, "Answer, citations and usage", True),
        (S_, U, "Answer with citations", True),
    ]
    park = next(i for i, st in enumerate(steps) if st[2].startswith("Parked"))
    last = next(i for i, st in enumerate(steps) if st[2] == "Answer, citations and usage")
    Y, y = [], 170
    for i in range(len(steps)):
        Y.append(y)
        y += 100 if i == park else (58 if steps[i][0] == steps[i][1] else 44)
    H = Y[-1] + 96
    s = Svg(W, H, "Sequence of a request: an employee asks a chat app of Prism AI Studio, which runs the published agent "
                  "on Prism-Agents; Prism-Agents starts a Prism AI Workflow instance, retrieves from Prism-RAG as the user, "
                  "calls the model through Prism Gateway, parks the run for an approval decided in Studio's inbox, resumes "
                  "from the checkpoint and returns a cited answer.")
    s.title("A request, end to end",
            "An employee asks a Studio app a question that needs knowledge and one tool call a person must approve.")

    # parked band
    b0, b1 = Y[park] + 16, Y[park + 1] - 26
    s.add(f'<rect x="30" y="{b0}" width="{W - 60}" height="{b1 - b0}" rx="10" fill="#FEF3C7"/>')

    # lane heads and lifelines
    for (name, c, actor), x in zip(lanes, X):
        s.line(x, 128, x, H - 64, dashed=True, color=LINE, marker=None, width=1.5)
        if c is GRAY:
            s.add(f'<rect x="{x - 80}" y="92" width="160" height="40" rx="10" fill="#FFFFFF" stroke="#9CA3AF"/>')
            if actor:
                s.person(x - 52, 112, SEAM)
                s.text(x + 10, 117, name, 14, INK, "600", "middle")
            else:
                s.text(x, 117, name, 14, INK, "600", "middle")
        else:
            s.add(f'<rect x="{x - 80}" y="92" width="160" height="40" rx="10" fill="{c["color"]}"/>')
            s.text(x, 117, name, 14, "#FFFFFF", "700", "middle")

    # the banner's words go over the lifelines
    s.text((X[F] + 8 + W - 30) / 2, (b0 + b1) / 2 + 5, "Parked: no process is held while the approver decides, "
           "for days if need be", 13, "#92400E", "600", "middle", bg="#FEF3C7")

    # the durable instance on the Prism AI Workflow lifeline
    s.add(f'<rect x="{X[F] - 6}" y="{Y[2] - 6}" width="12" height="{Y[last] - Y[2] + 12}" rx="4" '
          f'fill="{WF["tint"]}" stroke="{WF["color"]}" stroke-width="1.5"/>')

    for n, (a, b, label, reply) in enumerate(steps, 1):
        y = Y[n - 1]
        lw = tw(label, 12.5)
        if a == b:
            x = X[a] + 8
            s.add(f'<path d="M{x} {y} h46 v24 h-44" fill="none" stroke="{SEAM}" stroke-width="2" marker-end="url(#arr)"/>')
            # to the left of the loop, clear of the instance bar
            gx, ty = X[a] - 16 - (lw + 26), y + 16
        else:
            d = 1 if b > a else -1
            x1 = X[a] + d * (8 if a == F else 2)
            x2 = X[b] - d * (8 if b == F else 3)
            s.line(x1, y, x2, y, dashed=reply)
            gx, ty = (x1 + x2) / 2 - (lw + 26) / 2, y - 10
            if F not in (a, b) and min(X[a], X[b]) < X[F] < max(X[a], X[b]):
                gx = X[F] + 6  # start just past the instance bar
        # the step number sits just before its label, clear of the arrow
        s.text(gx + 26, ty, label, 12.5, INK, bg="#FFFFFF")
        s.add(f'<circle cx="{gx + 10:.1f}" cy="{ty - 4.5:.1f}" r="10" fill="{SEAM}"/>')
        s.text(gx + 10, ty - 0.5, str(n), 11, "#FFFFFF", "700", "middle")

    fy = H - 34
    s.line(36, fy - 4, 76, fy - 4)
    s.text(84, fy, "request", 12, MUTED)
    s.line(150, fy - 4, 190, fy - 4, dashed=True)
    s.text(198, fy, "reply", 12, MUTED)
    s.add(f'<rect x="250" y="{fy - 11}" width="12" height="14" rx="3" fill="{WF["tint"]}" stroke="{WF["color"]}" stroke-width="1.5"/>')
    s.text(270, fy, "the Prism AI Workflow instance: the run survives a restart at any step after the third. "
           "Without a context layer, steps 4 and 5 do not happen", 12, MUTED)
    s.text(W - 36, fy, f"One tenant, one run id and one trace through all {len(steps)} steps", 12, INK, "600", "end")
    s.save("prism-suite-request.svg")


# ---------------------------------------------------------------- figure 3: the Minimal profile
def minimal():
    s = Svg(980, 600, "The Minimal profile: one container runs Prism AI Studio's host with every role: Studio's design and "
                      "apps, Prism-Agents, Prism AI Workflow and Prism Gateway, and Prism-RAG when the deployment has a "
                      "context layer. It needs PostgreSQL and a model endpoint, which it reaches through Prism Gateway, "
                      "and can export to an optional OpenTelemetry collector.")
    s.title("The Minimal profile", "Studio's host with every role in one container. PostgreSQL and a model endpoint are all it needs.")
    s.add(f'<rect x="36" y="104" width="452" height="448" rx="14" fill="#FAFAFB" stroke="#9CA3AF" stroke-width="1.5"/>')
    s.text(58, 132, "One application container: Studio's host", 15, INK, "700")
    rows = [(ST, "roles design and apps", False), (AG, "role runtime", False), (WF, "role runtime", False),
            (RAG, "role context, when the deployment has a context layer", True),
            (GW, "role runtime · every model call passes it", False)]
    for i, (p, sub, opt) in enumerate(rows):
        y = 148 + i * 80
        dash = ' stroke-dasharray="6 4"' if opt else ""
        s.add(f'<rect x="58" y="{y}" width="408" height="66" rx="10" fill="{p["tint"]}" stroke="{p["color"]}" stroke-width="1.5"{dash}/>')
        s.text(78, y + 28, p["name"], 16, p["color"], "700")
        s.text(78, y + 50, sub, 12.5, MUTED)

    # PostgreSQL cylinder
    cx, top, w, h = 760, 112, 300, 230
    l, r = cx - w / 2, cx + w / 2
    s.add(f'<path d="M{l} {top + 16} V{top + h} a{w / 2} 16 0 0 0 {w} 0 V{top + 16}" fill="#F3F4F6" stroke="{SEAM}" stroke-width="1.5"/>')
    s.add(f'<ellipse cx="{cx}" cy="{top + 16}" rx="{w / 2}" ry="16" fill="#E5E7EB" stroke="{SEAM}" stroke-width="1.5"/>')
    s.text(cx, top + 50, "PostgreSQL", 16, INK, "700", "middle")
    s.text(cx, top + 68, "one database, row-level security per tenant", 11.5, MUTED, anchor="middle")
    for i, p in enumerate((ST, AG, WF, RAG, GW)):
        y = top + 80 + i * 29
        dash = ' stroke-dasharray="4 3"' if p is RAG else ""
        s.add(f'<rect x="{l + 30}" y="{y}" width="{w - 60}" height="24" rx="6" fill="#FFFFFF" stroke="{p["color"]}"{dash}/>')
        s.text(cx, y + 16.5, p["name"] + " schema", 12, p["color"], "600", "middle")

    gy = 148 + 4 * 80 + 33
    boxes = [(gy - 22, "Model endpoint", "hosted or local", False), (gy + 40, "OpenTelemetry collector", "optional", True)]
    for y, name, sub, opt in boxes:
        dash = ' stroke-dasharray="6 4"' if opt else ""
        s.add(f'<rect x="{l}" y="{y}" width="{w}" height="44" rx="10" fill="#FFFFFF" stroke="{"#9CA3AF" if opt else SEAM}" stroke-width="1.5"{dash}/>')
        s.text(cx, y + 27, f"{name}  ·  {sub}", 13, MUTED if opt else INK, "600", "middle")

    s.line(489, 220, l - 3, 220);              s.text(550, 210, "SQL", 12, MUTED, anchor="middle")
    s.line(467, gy, l - 3, gy);                s.text(550, gy - 10, "model calls", 12, MUTED, anchor="middle")
    s.line(489, gy + 62, l - 3, gy + 62, dashed=True, color=FAINT, marker="arrf")
    s.text(550, gy + 52, "OTLP", 12, MUTED, anchor="middle")
    s.text(36, 580, "Dashed: present only when the deployment has a context layer.", 12, MUTED)
    s.save("prism-suite-minimal-profile.svg")


# ---------------------------------------------------------------- figure 4: audit and lineage
def lineage():
    s = Svg(1240, 520, "Lineage: an answer leads back to citations, chunks, a document version and the source item; "
                       "an action to its tool call, approval, approvers and policy version; a run to its published "
                       "version, agent version, model calls and their usage and cost in Prism Gateway's ledger. "
                       "Answers and actions both belong to a run.")
    s.title("Audit and lineage", "Start from any result and walk back to its causes. Each arrow reads \"leads back to\".")
    NW, NH, GAP = 190, 58, 52
    col = lambda c: 40 + c * (NW + GAP)
    rows = {
        "answer": (118, [("An answer", None), ("Citations", RAG), ("Chunks", RAG), ("Document version", RAG), ("Source item", RAG)]),
        "run": (236, [("A run", None), ("Published version", ST), ("Agent version", AG), ("Model calls", AG), ("Usage and cost", GW)]),
        "action": (354, [("An action", None), ("Tool call", AG), ("Approval", WF), ("Approvers and\npolicy version", WF)]),
    }
    for y, nodes in rows.values():
        for c, (label, p) in enumerate(nodes):
            x = col(c)
            if p is None:
                s.add(f'<rect x="{x}" y="{y}" width="{NW}" height="{NH}" rx="12" fill="{SEAM}"/>')
                s.text(x + NW / 2, y + 35, label, 15, "#FFFFFF", "700", "middle")
            else:
                s.add(f'<rect x="{x}" y="{y}" width="{NW}" height="{NH}" rx="12" fill="{p["tint"]}" stroke="{p["color"]}" stroke-width="1.5"/>')
                lines = label.split("\n")
                for i, t in enumerate(lines):
                    s.text(x + NW / 2, y + 34 + (i - (len(lines) - 1) / 2) * 17, t, 14, INK, "600", "middle")
            if c:
                s.line(x - GAP + 2, y + NH / 2, x - 4, y + NH / 2)
    cx = col(0) + NW / 2
    s.line(cx, 118 + NH + 2, cx, 236 - 4)
    s.text(cx + 10, (118 + NH + 236) / 2 + 4, "belongs to", 12, MUTED)
    s.line(cx, 354 - 2, cx, 236 + NH + 4)
    s.text(cx + 10, (236 + NH + 354) / 2 + 4, "belongs to", 12, MUTED)

    ly = 452
    s.text(40, ly, "Record held by:", 12, MUTED, "600")
    x = 140
    for p in (ST, RAG, AG, WF, GW):
        s.add(f'<rect x="{x}" y="{ly - 12}" width="16" height="16" rx="4" fill="{p["tint"]}" stroke="{p["color"]}" stroke-width="1.5"/>')
        s.text(x + 24, ly, p["name"], 12, INK)
        x += 24 + tw(p["name"]) + 30
    s.text(40, ly + 26, "Every fact is also in the one hash-chained audit trail, with content referred to by hash",
           12, MUTED)
    s.save("prism-suite-lineage.svg")


# ---------------------------------------------------------------- simplification plan, section 9: order
def plan_order():
    NW, NH, GAP = 226, 118, 50
    col = lambda c: 36 + c * (NW + GAP)
    SUITE = dict(name="", color="#4B5563", tint="#F3F4F6")
    nodes = {  # key: (column, top, product, title, detail lines, state on 2026-12-30)
        # D and F are as revised on 2026-12-30: no Prism-RAG 1.0 ships as built, and its change into the
        # context layer was made before any release (the owner's decision).
        "A": (0, 250, SUITE, "Decide and name", ["ownership map, suite contract,", "the spike and the probe"], "decided; contract to write"),
        "B": (1, 104, WF, "Prism AI Workflow", ["PostgreSQL, MAF 1.29,", "approvals, erasure, tenancy"], "built, not released"),
        "C": (1, 250, GW, "Prism Gateway", ["model access, usage, cost,", "quotas and a ledger"], "built, not released"),
        "D": (1, 396, RAG, "Prism-RAG as built", ["tagged as the fixed point;", "no release 1.0 as built"], "not released: a tag"),
        "E": (2, 177, AG, "Prism-Agents 1.0", ["by extraction, on Prism AI", "Workflow and Prism Gateway"], "built, in review"),
        "F": (3, 250, RAG, "Prism-RAG context layer", ["made before any release;", "its duplicates are deleted"], "built, not released"),
        "G": (4, 250, SUITE, "Suite assets", ["profiles, dashboards and", "the operator guide"], "built in Studio's plan"),
    }
    W, H = col(4) + NW + 36, 600
    s = Svg(W, H, "Order of the simplification plan: A, decide and name, comes first; B, Prism AI Workflow, C, Prism "
                  "Gateway, and D, Prism-RAG as built, run side by side; E, Prism-Agents 1.0, needs B and C; F, Prism-RAG as "
                  "the context layer, follows D and E; G, suite assets, comes last. Each phase shows its state on "
                  "30 December 2026: nothing is released, D is a tag and not a release, and F was made before any release.")
    s.title("Order of the work", "Seven phases. An arrow means the phase it starts from must finish first. "
            "The line at the foot of each box is its state on 30 December 2026.")
    for key, (c, y, p, title, detail, state) in nodes.items():
        x = col(c)
        s.add(f'<rect x="{x}" y="{y}" width="{NW}" height="{NH}" rx="12" fill="{p["tint"]}" stroke="{p["color"]}" stroke-width="1.5"/>')
        s.add(f'<circle cx="{x + 26}" cy="{y + 28}" r="13" fill="{p["color"]}"/>')
        s.text(x + 26, y + 33, key, 14, "#FFFFFF", "700", "middle")
        s.text(x + 48, y + 33, title, 14.5, p["color"] if p is not SUITE else INK, "700")
        for i, t in enumerate(detail):
            s.text(x + 18, y + 60 + i * 17, t, 12.5, MUTED)
        done = not state.startswith(("not", "decided"))
        s.add(f'<line x1="{x + 12}" y1="{y + NH - 26}" x2="{x + NW - 12}" y2="{y + NH - 26}" stroke="{p["color"]}" stroke-opacity="0.35"/>')
        s.add(f'<circle cx="{x + 24}" cy="{y + NH - 13}" r="4.5" fill="{p["color"] if done else "#FFFFFF"}" stroke="{p["color"]}" stroke-width="1.5"/>')
        s.text(x + 36, y + NH - 9, state, 12, INK, "600")

    def right(k, dy):
        c, y, *_ = nodes[k]
        return col(c) + NW, y + dy

    def left(k, dy):
        c, y, *_ = nodes[k]
        return col(c), y + dy

    def elbow(a, b):
        (x1, y1), (x2, y2) = a, b
        xm = x1 + GAP / 2
        path = f"M{x1 + 1} {y1} H{xm} V{y2} H{x2 - 3}" if y1 != y2 else f"M{x1 + 1} {y1} H{x2 - 3}"
        s.add(f'<path d="{path}" fill="none" stroke="{SEAM}" stroke-width="2" marker-end="url(#arr)"/>')

    elbow(right("A", 30), left("B", 50))
    elbow(right("A", 55), left("C", 55))
    elbow(right("A", 80), left("D", 60))
    elbow(right("B", 50), left("E", 35))
    elbow(right("C", 40), left("E", 85))
    elbow(right("D", 60), left("F", 85))
    elbow(right("E", 60), left("F", 35))
    elbow(right("F", 55), left("G", 55))

    s.text(36, H - 42, "B, C and D do not depend on one another. E started from Prism-RAG's code as it stood, by the "
           "owner's decision of 23 December 2026.", 12.5, MUTED)
    s.text(36, H - 22, "Revised 30 December 2026: nothing is released. D is a tag of the platform as built, not a "
           "release, and F, Prism-RAG's change into the context layer, was made before any release.", 12.5, MUTED)
    lx = W - 36
    for p, name in ((SUITE, "whole suite"), (GW, "Prism Gateway"), (AG, "Prism-Agents"), (RAG, "Prism-RAG"),
                    (WF, "Prism AI Workflow")):
        w = tw(name) + 24
        lx -= w
        s.add(f'<rect x="{lx}" y="{58 + 30}" width="16" height="16" rx="4" fill="{p["tint"]}" stroke="{p["color"]}" stroke-width="1.5"/>')
        s.text(lx + 22, 100, name, 12, INK)
        lx -= 18
    s.text(lx, 100, "Phase works on:", 12, MUTED, "600", "end")
    s.save("prism-suite-plan-order.svg")


if __name__ == "__main__":
    request()
    minimal()
    lineage()
    plan_order()
