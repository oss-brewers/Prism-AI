#!/usr/bin/env python3
"""Maps assistants exported from Prism-RAG's pre-release Conversations module to Prism AI Studio (work package T9.1).

Reads:  an export of assistants as JSON: a list of assistants, or an object with "items" or "assistants", each in the shape the
        pre-release's GET /assistants/{id} gave (name, description, chatModel, generation, greeting, systemPrompt, variables, datasets,
        emptyResponse, features, agentic, webSearch).
Writes: into the output folder, for each assistant, <slug>.design.json, an agent design (schema 2.0) with one agent node, and
        <slug>.app.json, a chat app over that design with the assistant's greeting and features as its settings; and mapping.md, which
        lists what each assistant had that Studio holds elsewhere (datasets go to a context layer; web search to a tool of the catalogue).

An assistant of the pre-release becomes an app of kind "chat" over an agent design (design 06, section 2; L07, section 2). Import the designs
into a solution, publish them, and create the apps over the API or the client; this script makes the documents and changes nothing itself.

Usage: python tools/prism-studio-assistants.py <export.json> <output-folder> [--check]
       --check writes nothing and fails when an assistant cannot be mapped.
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

SLUG = re.compile(r"[^a-z0-9]+")
MAX_SLUG = 40
PRESETS = {
    "precise": {"temperature": 0.2, "topP": 0.75},
    "balanced": {"temperature": 0.5, "topP": 0.85},
    "creative": {"temperature": 0.8, "topP": 0.9},
}


def slug_of(name: str, taken: set[str]) -> str:
    base = SLUG.sub("-", name.lower()).strip("-") or "assistant"
    if not base[0].isalpha():
        base = "a-" + base
    base = base[:MAX_SLUG].rstrip("-")
    slug, n = base, 2
    while slug in taken:
        suffix = f"-{n}"
        slug = base[: MAX_SLUG - len(suffix)].rstrip("-") + suffix
        n += 1
    taken.add(slug)
    return slug


def parameters_of(generation: dict) -> dict:
    preset = str(generation.get("preset") or "precise").lower()
    values = dict(PRESETS.get(preset, {}))
    if preset == "manual":
        for key in ("temperature", "topP"):
            if isinstance(generation.get(key), (int, float)):
                values[key] = generation[key]
    if isinstance(generation.get("maxOutputTokens"), int):
        values["maxOutputTokens"] = generation["maxOutputTokens"]
    return values


def instructions_of(assistant: dict) -> str:
    prompt = str(assistant.get("systemPrompt") or "").strip() or "Answer the person's questions helpfully and briefly."
    # The pre-release put retrieved passages at {knowledge}; a Studio agent is given its knowledge by a context layer, not in its prompt.
    prompt = prompt.replace("{knowledge}", "").strip()
    for variable in assistant.get("variables") or []:
        key = variable.get("key") if isinstance(variable, dict) else None
        if key:
            prompt = prompt.replace("{" + key + "}", "{{sys.inputs." + key + "}}")
    return prompt


def design_of(assistant: dict) -> dict:
    config: dict = {"instructions": instructions_of(assistant), "model": assistant.get("chatModel") or "default"}
    parameters = parameters_of(assistant.get("generation") or {})
    if parameters:
        config["parameters"] = parameters
    return {
        "schemaVersion": "2.0",
        "kind": "agent",
        "settings": {},
        "variables": {"conversation": [], "environment": []},
        "nodes": [{"id": "agent", "type": "agent", "name": assistant.get("name") or "Assistant", "config": config}],
        "edges": [],
    }


def app_of(assistant: dict, slug: str) -> dict:
    features = assistant.get("features") or {}
    settings: dict = {"cancelOnLeave": False, "showReasoning": bool(features.get("showReasoning", False)), "showToolCalls": True}
    if assistant.get("greeting"):
        settings["greeting"] = assistant["greeting"]
    if features.get("followUpQuestions") or features.get("suggestions"):
        settings["followUps"] = True
    if features.get("attachments") is False:
        settings["attachments"] = {"enabled": False}
    fields = [
        {"name": v["key"], "label": v.get("label") or v["key"], "type": "text", "required": not v.get("optional", False)}
        for v in assistant.get("variables") or []
        if isinstance(v, dict) and v.get("key")
    ]
    if fields:
        settings["fields"] = fields
    return {"slug": slug, "name": (assistant.get("name") or slug)[:100], "kind": "chat", "design": slug, "access": "named", "settings": settings}


def notes_of(assistant: dict) -> list[str]:
    notes = []
    if assistant.get("datasets"):
        notes.append(f"answers from {len(assistant['datasets'])} dataset(s): give the design a context layer over them")
    if assistant.get("webSearch"):
        notes.append("searched the web: add a web search tool from the catalogue to the agent")
    if (assistant.get("agentic") or {}).get("enabled"):
        notes.append("answered agentically: the agent node plans and uses tools by itself; review its limits")
    if assistant.get("emptyResponse"):
        notes.append("had an answer for when nothing was retrieved: put it in the instructions")
    if assistant.get("hasAvatar"):
        notes.append("had an avatar, which apps do not keep")
    return notes


def read_export(path: Path) -> list[dict]:
    data = json.loads(path.read_text(encoding="utf-8"))
    if isinstance(data, dict):
        data = data.get("items") or data.get("assistants") or []
    if not isinstance(data, list):
        raise ValueError("the export is neither a list of assistants nor an object with items")
    return [a for a in data if isinstance(a, dict)]


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("export", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()

    assistants = read_export(args.export)
    taken: set[str] = set()
    report = ["# Assistants mapped to chat apps", "", "| Assistant | Design and app | To do by hand |", "|---|---|---|"]
    failures = []
    outputs: dict[str, dict] = {}
    for assistant in assistants:
        name = str(assistant.get("name") or "").strip()
        if not name:
            failures.append(f"an assistant without a name ({assistant.get('id', '?')})")
            continue
        slug = slug_of(name, taken)
        outputs[f"{slug}.design.json"] = design_of(assistant)
        outputs[f"{slug}.app.json"] = app_of(assistant, slug)
        report.append(f"| {name} | `{slug}` | {'; '.join(notes_of(assistant)) or '—'} |")

    if failures:
        print("Not mapped: " + "; ".join(failures), file=sys.stderr)
        if args.check:
            return 1
    if args.check:
        print(f"{len(outputs) // 2} assistant(s) can be mapped.")
        return 0

    args.output.mkdir(parents=True, exist_ok=True)
    for file, document in outputs.items():
        with open(args.output / file, "w", encoding="utf-8", newline="\n") as handle:
            json.dump(document, handle, indent=2, ensure_ascii=False)
            handle.write("\n")
    with open(args.output / "mapping.md", "w", encoding="utf-8", newline="\n") as handle:
        handle.write("\n".join(report) + "\n")
    print(f"Mapped {len(outputs) // 2} assistant(s) into {args.output}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
