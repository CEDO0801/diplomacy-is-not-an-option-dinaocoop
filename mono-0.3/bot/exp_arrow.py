"""Experiment (single copy A, no co-op): which prefab does an arrow come from, and does instantiating it crash?
Short output. Saves the game state? No: nothing is saved."""
import math
import sys
import time

from common import boot, parse_units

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

arrow = obj = fly = None
end = time.time() + 180
while time.time() < end and not obj:
    for kind in ("ProjectileFlyData", "ProjectileStuckData"):
        r = a.cmd(f"find {kind} 1")
        if r.get("ids"):
            arrow = r["ids"].split()[0]
            o = a.cmd(f"get {arrow} ObjectId")
            if o.get("ok"):
                obj = o["value"]
                fly = a.cmd(f"get {arrow} {kind}").get("value", "")
                print("arrow", arrow, kind, "ObjectId", obj)
                break
    time.sleep(0.1)
if not obj:
    raise SystemExit("no arrow seen")
objid = int(obj.split("=")[1].split(";")[0])
print("prefabs with that ObjectId:", a.cmd(f"prefabs {objid}").get("prefabs"))
print("live arrow data:", fly[:400])
a.cmd("timecmd 2")
time.sleep(1)
for pf in a.cmd(f"prefabs {objid}").get("prefabs", "").split():
    pid = pf.split("(")[0]
    print("spawn from", pf, "->", a.cmd(f"spawn {pid} {cx:.1f} 0 {cz:.1f}"))
    a.cmd("timecmd 3")
    time.sleep(3)
    print("  still alive:", a.cmd("status").get("frame"))
    a.cmd("timecmd 2")
    time.sleep(1)
print("done, no crash")
