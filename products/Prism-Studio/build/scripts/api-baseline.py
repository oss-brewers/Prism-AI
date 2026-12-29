"""The public-API baselines of the packed assemblies (PublicApiAnalyzers: PublicAPI.Shipped.txt and PublicAPI.Unshipped.txt).

   python build/scripts/api-baseline.py <project folder>     adds the members a build reports as missing (RS0016) to its PublicAPI.Unshipped.txt
   python build/scripts/api-baseline.py --packed             the same for every packed project (Directory.Build.props, PrismStudioPackages),
                                                             creating the two files where a project has none, in one build of the solution
   python build/scripts/api-baseline.py --packed --ship      then moves every Unshipped line into Shipped: the baseline of a release (T12.7)

Run it after adding public API on purpose; review the diff. The build's own messages quote each member exactly as the baseline holds it.
A line '*REMOVED*<member>' in Unshipped takes the member out of Shipped when shipped.
"""
import io, os, re, subprocess, sys

HEADER = "#nullable enable"
PRODUCT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))


def read_lines(path):
    if not os.path.exists(path):
        return [HEADER]
    return io.open(path, encoding="utf-8").read().splitlines() or [HEADER]


def write_lines(path, header, body):
    io.open(path, "w", encoding="utf-8", newline="\n").write("\n".join(header + sorted(set(b for b in body if b.strip()))) + "\n")


def packed_projects():
    props = io.open(os.path.join(PRODUCT, "Directory.Build.props"), encoding="utf-8").read()
    names = [n for n in re.search(r"<PrismStudioPackages>(.*?)</PrismStudioPackages>", props).group(1).split(";") if n]
    found = {}
    for top, _, files in os.walk(os.path.join(PRODUCT, "src")):
        if "node_modules" in top or os.sep + "bin" in top or os.sep + "obj" in top:
            continue
        for f in files:
            if f.endswith(".csproj") and f[:-7] in names:
                found[f[:-7]] = top
    missing = [n for n in names if n not in found]
    if missing:
        sys.exit(f"no project folder for {', '.join(missing)}")
    return [found[n] for n in names]


def missing_symbols(build_target, project_of=None):
    """RS0016 symbols a build reports, by project folder. Every warning stays a warning, so that one project's missing members do not stop
    the build of those that reference it."""
    out = subprocess.run(["dotnet", "build", build_target, "-v", "q", "--nologo", "-nodeReuse:false", "-p:TreatWarningsAsErrors=false",
                          "-p:WarningsAsErrors="], capture_output=True, text=True, encoding="utf-8", errors="replace", cwd=PRODUCT).stdout
    found = {}
    for match in re.finditer(r"RS0016: Symbol '(.+)' is not part of the declared public API[^\[\n]*\[(.+?\.csproj)", out):
        folder = os.path.normcase(os.path.dirname(match.group(2)))
        found.setdefault(folder, set()).add(match.group(1))
    return found


def add_unshipped(folder, symbols):
    path = os.path.join(folder, "PublicAPI.Unshipped.txt")
    lines = read_lines(path)
    added = [s for s in symbols if s not in lines]
    write_lines(path, lines[:1], lines[1:] + added)
    print(f"{len(added)} member(s) added to {os.path.relpath(path, PRODUCT)}")


def ship(folder):
    shipped_path, unshipped_path = os.path.join(folder, "PublicAPI.Shipped.txt"), os.path.join(folder, "PublicAPI.Unshipped.txt")
    shipped, unshipped = read_lines(shipped_path), read_lines(unshipped_path)
    removed = {l[len("*REMOVED*"):] for l in unshipped[1:] if l.startswith("*REMOVED*")}
    body = [l for l in shipped[1:] if l not in removed] + [l for l in unshipped[1:] if not l.startswith("*REMOVED*")]
    write_lines(shipped_path, shipped[:1], body)
    write_lines(unshipped_path, [HEADER], [])
    print(f"{os.path.relpath(shipped_path, PRODUCT)}: {len(set(b for b in body if b.strip()))} member(s) shipped")


def main():
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    if "--packed" in sys.argv:
        folders = packed_projects()
        for folder in folders:
            for name in ("PublicAPI.Shipped.txt", "PublicAPI.Unshipped.txt"):
                if not os.path.exists(os.path.join(folder, name)):
                    write_lines(os.path.join(folder, name), [HEADER], [])
        found = missing_symbols("Prism.Studio.slnx")
    elif args:
        folders = [os.path.abspath(args[0])]
        project = next(f for f in os.listdir(folders[0]) if f.endswith(".csproj"))
        found = missing_symbols(os.path.join(folders[0], project))
    else:
        sys.exit(__doc__)
    for folder in folders:
        add_unshipped(folder, sorted(found.get(os.path.normcase(folder), set())))
        if "--ship" in sys.argv:
            ship(folder)


if __name__ == "__main__":
    main()
