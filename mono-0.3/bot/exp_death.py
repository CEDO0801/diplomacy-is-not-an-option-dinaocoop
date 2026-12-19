"""Experiment (host A only needed, guest may run): send soldiers into combat and record what a projectile, a dying
unit and a corpse look like (component layouts), and how long each lives. Short output."""
import sys
import time
import math

from common import boot, parse_units
from drv import Driver

W, H = 1280, 720
a = boot(47811, sys.argv[1] if len(sys.argv) > 1 else "test 1")
time.sleep(2)
soldiers = [u for u in parse_units(a.cmd("units 1000")) if 40 < u[4] < W - 40 and 100 < u[5] < H - 100]
xs, ys = [u[4] for u in soldiers], [u[5] for u in soldiers]
a.drag(0, max(5, min(xs) - 25), max(5, min(ys) - 25), min(W - 5, max(xs) + 25), min(H - 5, max(ys) + 25))
time.sleep(0.7)
cx = sum(u[2] for u in soldiers) / len(soldiers)
cz = sum(u[3] for u in soldiers) / len(soldiers)
enemies = [tuple(map(float, it.split()[2:4])) for it in a.cmd("census")["list"].split(";") if it.startswith("enemy ") and it.split()[4] == "1"]
ex, ez = min(enemies, key=lambda p: math.hypot(p[0] - cx, p[1] - cz))
sp = a.cmd(f"toscreen {ex} 0 {ez}")
a.click(1, min(max(sp["x"], 20), W - 20), min(max(sp["y"], 20), H - 20))
a.cmd("virtual off")
a.cmd("timecmd 4")

seen = {}
layouts = {}
end = time.time() + 240
while time.time() < end:
    for kind in ("ProjectileFlyData", "ProjectileStuckData", "Dead", "DeadInProgress", "DeadProcessed", "CorpseReserve"):
        r = a.cmd(f"find {kind} 3")
        for i in r.get("ids", "").split():
            if (kind, i) in seen:
                continue
            seen[(kind, i)] = time.time()
            if kind not in layouts:
                c = a.cmd(f"comps {i}")
                layouts[kind] = c.get("comps", c.get("error"))
                print(f"first {kind} {i}: {c.get('count')} components")
    if len(layouts) >= 5 and time.time() > end - 200:
        break
    time.sleep(0.5)

for kind, comps in layouts.items():
    names = [n.split("=")[0].replace("Components.RawComponents.", "R.").replace("Components.", "C.") for n in comps.split()]
    print(f"\n== {kind}: " + " ".join(n for n in names if not n.startswith(("Unity.Rendering", "Unity.Transforms.Ch"))))
# follow one dead unit: does it keep its entity, which category does it end in?
r = a.cmd("find Dead 1")
if r.get("ids"):
    i = r["ids"].split()[0]
    for _ in range(12):
        c = a.cmd(f"comps {i}")
        flags = [n.split("=")[0].split(".")[-1] for n in c.get("comps", "").split() if any(k in n for k in ("Dead", "Corpse", "Enemy", "Citizen", "MoveHeading", "ObjectId"))]
        print(f"t+{_ * 5:3d}s {i}: {c.get('error') or ' '.join(flags)}")
        if c.get("error"):
            break
        time.sleep(5)
