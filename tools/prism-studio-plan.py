#!/usr/bin/env python3
"""Checks Prism AI Studio's implementation plan and regenerates its traceability matrix.

Run from anywhere:  python tools/prism-studio-plan.py [--check] [--root <a copy of design/Prism-Studio>]

It reads the requirements and the phase documents of the plan, and
  - checks that every work package's header is well formed, that its dependencies exist and come
    before it, and that every requirement it names exists;
  - checks that every requirement is named by a work package, or is in the README's list of what
    version 1.0 does not build;
  - checks that the README's and STATUS's totals of work packages and engineer-weeks equal the phases';
  - checks that STATUS lists every work package once, with the plan's title, size and dependencies,
    and names for each interim measure the work packages that build it;
  - writes design/Prism-Studio/implementation/14-traceability-matrix.md (or, with --check, fails if it would change).

The phase documents are the source of the plan. STATUS.md is maintained by hand and is only checked.
"""
from __future__ import annotations

import glob
import io
import os
import re
import sys

ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "design", "Prism-Studio"))
# --root <folder> checks a copy of design/Prism-Studio instead (the build's gate tests use it on a copy with a stale matrix).
if "--root" in sys.argv:
    ROOT = os.path.abspath(sys.argv[sys.argv.index("--root") + 1])
REQUIREMENTS = os.path.join(ROOT, "product", "requirements", "system-requirements.md")
PLAN = os.path.join(ROOT, "implementation")
MATRIX = os.path.join(PLAN, "14-traceability-matrix.md")
SIZES = {"S": 0.5, "M": 1.0, "L": 2.0}
PRIORITIES = ("Must", "Should", "Could")

# Requirements whose last column says how they are verified, not how important they are.
QUALITY_AREAS = {"PERF", "REL", "SEC", "UX", "OBS"}
# Conditions on a component: the last column is the interim measure Studio takes.
CONDITION_AREAS = {"DEP"}

KEY = r"T\d+\.\d+"
HEADER = re.compile(
    rf"({KEY}) — (.*?)\n\n\*\*Requirements:\*\* (.*?) · \*\*Design:\*\* (.*?) · "
    r"\*\*Depends on:\*\* (.*?) · \*\*Size:\*\* (\w+)")
TEST_NAME = re.compile(r"`([A-Za-z][A-Za-z.]*(?:Tests|Suite|Journey|\.test\.ts)|TCK-[A-Z-]+)`")


def read(path: str) -> str:
    with io.open(path, encoding="utf-8") as handle:
        return handle.read()


def fail(message: str) -> None:
    print(f"prism-studio-plan: {message}", file=sys.stderr)
    sys.exit(1)


def weeks(value: float) -> str:
    return f"{value:g}"


def phase_of(key: str) -> str:
    return key.split(".")[0]


def number_of(key: str) -> tuple[int, int]:
    phase, package = key[1:].split(".")
    return int(phase), int(package)


def requirements() -> tuple[list[str], dict[str, dict]]:
    order, info, section = [], {}, None
    for line in read(REQUIREMENTS).split("\n"):
        heading = re.match(r"^### (\d+\.\d+) (.*)", line)
        if heading:
            section = (heading.group(1), heading.group(2))
        row = re.match(r"^\| (STU-[A-Z]+-\d+) \| (.*) \| ([^|]*) \|\s*$", line)
        if row:
            if row.group(1) in info:
                fail(f"the requirements define {row.group(1)} twice")
            order.append(row.group(1))
            info[row.group(1)] = {"text": row.group(2), "last": row.group(3).strip(), "section": section}
    return order, info


def not_built(info: dict[str, dict]) -> dict[str, str]:
    """The README's table of requirements that version 1.0 does not build."""
    readme = read(os.path.join(PLAN, "README.md"))
    part = re.search(r"^## Not built in version 1\.0\n(.*?)(?=^## )", readme, re.M | re.S)
    if not part:
        fail("README: no section 'Not built in version 1.0'")
    found = {}
    for row in re.finditer(r"^\| (STU-[A-Z]+-\d+) \| (.*?) \|\s*$", part.group(1), re.M):
        if row.group(1) not in info:
            fail(f"README: 'Not built in version 1.0' names {row.group(1)}, which the requirements do not have")
        if info[row.group(1)]["last"] == "Must":
            fail(f"README: {row.group(1)} is a Must and cannot be left out of version 1.0")
        found[row.group(1)] = row.group(2)
    return found


def work_packages() -> tuple[list[str], dict[str, dict], dict[str, str]]:
    order, packages, phases = [], {}, {}
    for path in sorted(glob.glob(os.path.join(PLAN, "[01][0-9]-phase-*.md"))):
        name = os.path.basename(path)
        text = read(path)
        title = re.match(r"# Phase (T\d+) — (.*)", text)
        if not title:
            fail(f"{name}: no phase title")
        phase = title.group(1)
        phases[phase] = title.group(2)
        summary = dict((row.group(1), (row.group(2), row.group(3), row.group(4))) for row in re.finditer(
            rf"^\| ({KEY}) \| (.*?) \| (\w) \| (.*?) \|\s*$", text.split("\n---\n")[0], re.M))
        keys = []
        for part in re.split(r"^### ", text, flags=re.M)[1:]:
            header = HEADER.match(part)
            if not header:
                fail(f"{name}: a work package header is not well formed: {part[:60]!r}")
            key = header.group(1)
            if phase_of(key) != phase:
                fail(f"{name}: {key} is not a work package of phase {phase}")
            if key in packages:
                fail(f"{key} is defined twice")
            for row in ("Starts from", "Code", "Tests", "Verify", "Done when"):
                if not re.search(rf"^\| {row} \| ", part, re.M):
                    fail(f"{key}: no row '{row}'")
            if header.group(6) not in SIZES:
                fail(f"{key}: unknown size {header.group(6)}")
            if key not in summary:
                fail(f"{name}: the summary table has no row for {key}")
            if summary[key] != (header.group(2), header.group(6), header.group(5)):
                fail(f"{name}: the summary row of {key} does not have the package's title, size and dependencies")
            tests = re.search(r"^\| Tests \| (.*) \|$", part, re.M)
            names = []
            for test in TEST_NAME.findall(tests.group(1)) if tests else []:
                if test not in names:
                    names.append(test)
            packages[key] = {
                "title": header.group(2), "requirements": header.group(3), "design": header.group(4),
                "depends": header.group(5), "size": header.group(6), "tests": names,
            }
            order.append(key)
            keys.append(key)
        if sorted(summary) != sorted(keys):
            fail(f"{name}: the summary table and the work packages differ")
        counts = re.search(r"\*\*Work packages:\*\* (\d+) · \*\*Engineer-weeks:\*\* ([\d.]+)", text)
        effort = weeks(sum(SIZES[packages[key]["size"]] for key in keys))
        if not counts or int(counts.group(1)) != len(keys) or counts.group(2) != effort:
            fail(f"{name}: the phase should say {len(keys)} work packages and {effort} engineer-weeks")
    if order != sorted(order, key=number_of):
        fail("the work packages are not in order")
    return order, packages, phases


def expand_requirements(text: str) -> list[str]:
    found = []
    for match in re.finditer(r"(STU-[A-Z]+)-(\d+)(?: to (?:STU-[A-Z]+-)?(\d+))?", text):
        first, last = int(match.group(2)), int(match.group(3) or match.group(2))
        found += [f"{match.group(1)}-{number}" for number in range(first, last + 1)]
    return found


def expand_dependencies(text: str) -> list[str]:
    found = []
    for match in re.finditer(rf"(T\d+)\.(\d+)(?: to (?:T\d+\.)?(\d+))?", text):
        first, last = int(match.group(2)), int(match.group(3) or match.group(2))
        found += [f"{match.group(1)}.{number}" for number in range(first, last + 1)]
    return found


def matrix(order, info, package_order, packages, left_out) -> str:
    covered: dict[str, list[str]] = {}
    for key in package_order:
        for requirement in expand_requirements(packages[key]["requirements"]):
            if requirement not in info:
                fail(f"{key} names {requirement}, which the requirements do not have")
            if requirement in left_out:
                fail(f"{key} names {requirement}, which the README says version 1.0 does not build")
            if key not in covered.setdefault(requirement, []):
                covered[requirement].append(key)

    lines = ["# 14 — Traceability Matrix\n",
             "Requirement → work package → proving tests. Generated by `tools/prism-studio-plan.py` from the phase documents: a "
             "requirement's work packages are those whose **Requirements** line names it, and its tests are the test classes, "
             "suites and kits those packages list. A quality requirement shows the verification its own row of the requirements "
             "names; the suite that performs it is in T12.5. A condition on a component (section 7.17) shows the packages that "
             "build Studio's interim measure. Regenerate after any change to a phase document.\n"]
    section = None
    status = read(os.path.join(PLAN, "STATUS.md"))
    for requirement in order:
        if requirement.split("-")[1] in CONDITION_AREAS:
            rows = re.findall(rf"^\| {requirement} \| [^|]* \| ([^|]*) \| ", status, re.M)
            if rows != [", ".join(covered.get(requirement, []))]:
                fail(f"STATUS: the interim measure of {requirement} should be built by "
                     f"{', '.join(covered.get(requirement, []))}")
    for requirement in order:
        entry = info[requirement]
        area = requirement.split("-")[1]
        if entry["section"] != section:
            section = entry["section"]
            lines.append(f"\n## {section[0]} {section[1]}\n")
            lines.append("| Requirement | Priority | Work packages | Proving tests |\n|---|---|---|---|")
        priority = entry["last"] if entry["last"] in PRIORITIES else "—"
        if requirement in left_out:
            lines.append(f"| {requirement} | {priority} | Not in version 1.0 | {left_out[requirement]} |")
            continue
        if requirement not in covered:
            fail(f"{requirement} has no work package, and the README does not list it as left out of version 1.0")
        tests: list[str] = []
        for key in covered[requirement]:
            for test in packages[key]["tests"]:
                if test not in tests:
                    tests.append(test)
        shown = ", ".join(f"`{test}`" for test in tests[:5]) + (" …" if len(tests) > 5 else "")
        if area in QUALITY_AREAS:
            shown = entry["last"]
        lines.append(f"| {requirement} | {priority} | {', '.join(covered[requirement])} | "
                     f"{shown or 'The record of the package'} |")

    def count(priority: str, among) -> int:
        return sum(1 for r in among if info[r]["last"] == priority)

    lines.append("\n## Coverage\n")
    lines.append("| | Requirements | Built by a work package | Not in version 1.0 |\n|---|---|---|---|")
    for priority in PRIORITIES:
        lines.append(f"| {priority} | {count(priority, order)} | {count(priority, covered)} | {count(priority, left_out)} |")
    quality = [r for r in order if r.split("-")[1] in QUALITY_AREAS]
    conditions = [r for r in order if r.split("-")[1] in CONDITION_AREAS]
    lines.append(f"| Quality | {len(quality)} | {sum(1 for r in quality if r in covered)} | 0 |")
    lines.append(f"| Conditions on components | {len(conditions)} | {sum(1 for r in conditions if r in covered)} | 0 |")
    lines.append(f"| **Total** | **{len(order)}** | **{len(covered)}** | **{len(left_out)}** |\n")

    lines.append("\n## Work packages to requirements\n")
    lines.append("| Work package | Title | Size | Requirements |\n|---|---|---|---|")
    for key in package_order:
        lines.append(f"| {key} | {packages[key]['title']} | {packages[key]['size']} | {packages[key]['requirements']} |")
    return "\n".join(lines) + "\n"


def check_plan(package_order, packages, phases) -> None:
    for key in package_order:
        for dependency in expand_dependencies(packages[key]["depends"]):
            if dependency not in packages:
                fail(f"{key} depends on {dependency}, which does not exist")
            if number_of(dependency) >= number_of(key) and phase_of(dependency) == phase_of(key):
                fail(f"{key} depends on {dependency}, which does not come before it in the same phase")
    # No cycle across phases.
    state: dict[str, int] = {}

    def visit(key: str, path: list[str]) -> None:
        if state.get(key) == 2:
            return
        if state.get(key) == 1:
            fail("the dependencies form a cycle: " + " -> ".join(path + [key]))
        state[key] = 1
        for dependency in expand_dependencies(packages[key]["depends"]):
            visit(dependency, path + [key])
        state[key] = 2

    for key in package_order:
        visit(key, [])

    total = sum(SIZES[packages[key]["size"]] for key in package_order)
    readme = read(os.path.join(PLAN, "README.md"))
    status = read(os.path.join(PLAN, "STATUS.md"))
    for phase in sorted(phases, key=lambda p: int(p[1:])):
        keys = [key for key in package_order if phase_of(key) == phase]
        effort = weeks(sum(SIZES[packages[key]["size"]] for key in keys))
        if not re.search(rf"^\| {phase} \| .* \| {len(keys)} \| {re.escape(effort)} \|", readme, re.M):
            fail(f"README: phase {phase} should have {len(keys)} work packages and {effort} engineer-weeks")
        if not re.search(rf"^\| {phase} .* \| {len(keys)} \| {re.escape(effort)} \|", status, re.M):
            fail(f"STATUS: phase {phase} should have {len(keys)} work packages and {effort} engineer-weeks")
    for text, name in ((readme, "README"), (status, "STATUS")):
        if f"**{len(package_order)}** | **{weeks(total)}**" not in text:
            fail(f"{name}: the total should be {len(package_order)} work packages and {weeks(total)} engineer-weeks")
    for key in package_order:
        rows = re.findall(rf"^\| {re.escape(key)} \| (.*?) \| (\w) \| (.*?) \| ", status, re.M)
        if len(rows) != 1:
            fail(f"STATUS: {key} should have exactly one row, and has {len(rows)}")
        if rows[0] != (packages[key]["title"], packages[key]["size"], packages[key]["depends"]):
            fail(f"STATUS: the row of {key} does not have the plan's title, size and dependencies")


def main() -> None:
    order, info = requirements()
    package_order, packages, phases = work_packages()
    left_out = not_built(info)
    check_plan(package_order, packages, phases)
    text = matrix(order, info, package_order, packages, left_out)
    if "--check" in sys.argv:
        if not os.path.exists(MATRIX) or read(MATRIX) != text:
            fail("14-traceability-matrix.md is not up to date: run this script without --check")
    else:
        with io.open(MATRIX, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)
    print(f"prism-studio-plan: {len(order)} requirements ({len(left_out)} not in version 1.0), "
          f"{len(package_order)} work packages, "
          f"{weeks(sum(SIZES[packages[k]['size']] for k in package_order))} engineer-weeks; the plan is consistent")


if __name__ == "__main__":
    main()
