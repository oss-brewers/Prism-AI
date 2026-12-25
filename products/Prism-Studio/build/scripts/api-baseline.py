"""Adds the public members that a build reports as missing from a package's baseline (RS0016) to its PublicAPI.Unshipped.txt.

   python build/scripts/api-baseline.py <project folder>

Run it after adding public API on purpose; review the diff. The build's own messages quote each member exactly as the baseline holds it.
"""
import io, os, re, subprocess, sys

folder = sys.argv[1]
project = next(f for f in os.listdir(folder) if f.endswith(".csproj"))
out = subprocess.run(["dotnet", "build", os.path.join(folder, project), "-v", "q", "--nologo", "-p:TreatWarningsAsErrors=false"],
                     capture_output=True, text=True).stdout
symbols = sorted(set(re.findall(r"RS0016: Symbol '(.+?)' is not part of the declared public API", out)))
path = os.path.join(folder, "PublicAPI.Unshipped.txt")
lines = io.open(path, encoding="utf-8").read().splitlines()
added = [s for s in symbols if s not in lines]
header, body = lines[:1], lines[1:]
io.open(path, "w", encoding="utf-8", newline="\n").write("\n".join(header + sorted(set(body + added))) + "\n")
print(f"{len(added)} member(s) added to {path}")
