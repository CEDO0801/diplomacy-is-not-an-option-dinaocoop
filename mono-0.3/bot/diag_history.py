"""Diagnose the exact-time comparison: for the worst units, print host speed between its two frames around the guest's
session time and the guest's nearest unit. Copies must be running in a game (host speed is set to 4)."""
import math
import time
from collections import defaultdict

from drv import Driver

a, b = Driver(47811), Driver(47812)
a.cmd("timecmd 4")
time.sleep(2)
a.cmd("history on")
time.sleep(0.8)
cb = b.cmd("census")
t = cb["session"]
ca = a.cmd(f"censusat {t}")
c0 = a.cmd(f"censusat {t - 0.1}")
a.cmd("history off")


def parse(c):
    out = {}
    for it in c["list"].split(";"):
        p = it.split()
        if len(p) >= 6:
            out[p[5]] = (p[0], int(p[1]), float(p[2]), float(p[3]))
    return out


ha, h0, gb = parse(ca), parse(c0), defaultdict(list)
for it in cb["list"].split(";"):
    p = it.split()
    if len(p) >= 6:
        gb[(p[0], int(p[1]))].append((float(p[2]), float(p[3]), p[5]))
rows = []
for hid, (cat, obj, x, z) in ha.items():
    cands = gb.get((cat, obj), [])
    if not cands:
        continue
    d, gx, gz, gid = min((math.hypot(x - q[0], z - q[1]), q[0], q[1], q[2]) for q in cands)
    speed = math.hypot(x - h0[hid][2], z - h0[hid][3]) / 0.1 if hid in h0 else -1
    rows.append((d, cat, obj, hid, gid, speed))
rows.sort(reverse=True)
print(f"guest session {t:.3f}, host frame gap {ca.get('frameGap'):.3f}")
for d, cat, obj, hid, gid, speed in rows[:6]:
    print(f"{d:6.2f} m {cat} {obj} host {hid} guest {gid} host speed {speed:5.1f} m/s (session)")
print("units with host speed > 20 m/s:", sum(1 for r in rows if r[5] > 20))
a.cmd("timecmd 3")
