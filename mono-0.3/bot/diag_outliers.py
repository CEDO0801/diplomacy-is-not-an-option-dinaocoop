"""Diagnose: census both copies at the same moment, list the worst host units (nearest guest unit of the same
category+type) with host entity id and a few of its components. Copies must be running in a game."""
import math
import threading
from collections import defaultdict

from drv import Driver

a, b = Driver(47811), Driver(47812)
res = {}
th = [threading.Thread(target=lambda n, d: res.__setitem__(n, d.cmd("census")), args=x) for x in (("A", a), ("B", b))]
for t in th:
    t.start()
for t in th:
    t.join()


def items(c):
    out = defaultdict(list)
    for it in c["list"].split(";"):
        p = it.split()
        if len(p) >= 6:
            out[(p[0], int(p[1]))].append((float(p[2]), float(p[3]), p[5], p[4]))
    return out


ga, gb = items(res["A"]), items(res["B"])
worst = []
for key, pa in ga.items():
    pb = gb.get(key, [])
    for x, z, eid, mover in pa:
        d = min((math.hypot(x - q[0], z - q[1]) for q in pb), default=999)
        worst.append((d, key, eid, x, z, mover))
worst.sort(reverse=True)
print("session host", res["A"]["session"], "guest", res["B"]["session"])
for d, key, eid, x, z, mover in worst[:8]:
    comps = a.cmd(f"comps {eid}").get("comps", "")
    flags = [n.split("=")[0].split(".")[-1] for n in comps.split()
             if any(k in n for k in ("Inside", "Tower", "Dead", "Loiter", "Squad", "Fight", "Navigation+AgentStatus", "Hide", "Disabled", "Cocoon", "Construction", "Worker", "Builder"))]
    print(f"{d:6.2f} m {key} host {eid} at {x:.1f},{z:.1f} mover={mover} | {' '.join(flags)}")
