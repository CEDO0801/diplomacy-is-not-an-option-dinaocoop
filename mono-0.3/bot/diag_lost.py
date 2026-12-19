"""Find host units without a guest counterpart (paused) and ask the guest's co-op mod what it maps them to."""
import math
import time
from collections import defaultdict

from drv import Driver

a, b = Driver(47811), Driver(47812)
a.cmd("timecmd 2")
time.sleep(3)


def items(c):
    out = defaultdict(list)
    for i in c["list"].split(";"):
        p = i.split()
        if len(p) >= 6:
            out[(p[0], p[1])].append((float(p[2]), float(p[3]), p[5]))
    return out


ha, gb = items(a.cmd("census")), items(b.cmd("census"))
found = 0
for key, hs in ha.items():
    gs = list(gb.get(key, []))
    for x, z, hid in hs:
        if gs:
            j = min(range(len(gs)), key=lambda k: math.hypot(gs[k][0] - x, gs[k][1] - z))
            if math.hypot(gs[j][0] - x, gs[j][1] - z) < 0.05:
                gs.pop(j)
                continue
        found += 1
        if found <= 4:
            print(key, "host", hid, f"at {x:.1f},{z:.1f} -> guest map:", b.cmd(f"coopmap {hid}"))
print("host units without guest counterpart:", found)
