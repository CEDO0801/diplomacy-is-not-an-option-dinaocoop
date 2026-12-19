"""Load a save in A and print the component layout of a few citizens (grouped by archetype)."""
import sys
import time
from collections import Counter

from common import boot, parse_units

d = boot(47811, sys.argv[1] if len(sys.argv) > 1 else "test 1")
time.sleep(3)
units = parse_units(d.cmd("units 1000"))
layouts = {}
for u in units:
    r = d.cmd(f"comps {u[0]}:{u[1]}")
    if r.get("ok"):
        layouts.setdefault(r["comps"], []).append(f"{u[0]}:{u[1]}")
print(f"{len(units)} citizens, {len(layouts)} distinct component layouts")
all_names = Counter()
for comps, ids in sorted(layouts.items(), key=lambda kv: -len(kv[1])):
    names = comps.split()
    all_names.update(n.split("=")[0] for n in names)
    total = sum(int(n.split("=")[1]) for n in names)
    print(f"\n== {len(ids)} entities ({ids[:3]}), {len(names)} components, {total} bytes")
    print("  " + "\n  ".join(names))
