"""Guest farm while/after the host did something itself: 0 nothing, 1 host built a farm itself, 2 host began one and
cancelled, 3 host is in the middle of placing a farm, 4 host placing another building, 5 host has a building selected,
6 host opened the research window, 7 host mouse outside / over its UI. Owner's sandbox save."""
import sys, time
from start_pair import start
a, b = start("sandbox owner")
a.cmd("res 9000"); time.sleep(2)
def log(c, s): return [l.strip()[19:] for l in open(f"D:/coop-test/dinao/{c}/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if s in l]
def prev(d): return len(d.cmd("find CurrentBuildingForConstruction 60")["ids"].split())
def farms(): return a.cmd("find Farm 90").get("count") or 0
def at(d, x, z):
    d.cmd(f"campos {x} {z}"); time.sleep(.35)
    s = d.cmd(f"toscreen {x} 0 {z}"); sx, sy = int(s["x"]), int(s["y"])
    d.cmd(f"mouse {sx - 20} {sy}"); time.sleep(.12); d.cmd(f"mouse {sx} {sy}"); time.sleep(.25); d.click(0, sx, sy, hold=.06); time.sleep(.3)
def cand(cx, cz): return [(cx, cz)] + [(cx + dx, cz + dz) for dz in range(-60, 61, 20) for dx in range(-60, 61, 20)]
def place(d, cx, cz, stop=99):
    """places a farm with all fields by clicks; stops after `stop` successful places"""
    d.cmd("cmd ConstructionSelectCommand param 89"); time.sleep(.9)
    st, n, f0, s0 = prev(d), 0, farms(), len(log("B", "guest -> host farm"))
    for x, z in cand(cx, cz):
        at(d, x, z)
        p = prev(d)
        if p != st: n += 1; st = p
        if n >= stop: break
        if d is a and farms() > f0 and p == 0 or d is b and len(log("B", "guest -> host farm")) > s0 or n >= 6: break
    return n
def leave(d):
    for _ in range(5): d.click(1, 300, 620); time.sleep(.35)
centers = [(80, -35), (137, -49), (-100, 60), (-90, -90), (150, 80), (20, 130), (-150, 0), (90, 120)]
res = {}
def guest(label, c):
    f0 = farms(); k = len(log("A", "refused"))
    n = place(b, *c); time.sleep(6)
    ok = farms() - f0
    print(f"{label}: guest placed {n}, host farms +{ok}, refused {[l[:110] for l in log('A', 'refused')][k:]}", flush=True)
    res[label] = ok >= 1; leave(b)
import json
def single(obj, x, z, rot):
    b.cmd(f"cmd ConstructionSelectCommand param {obj}"); time.sleep(.8)
    for _ in range(rot): b.cmd("cmd ConstructionRotateCommand param 1 late"); time.sleep(.35)
    at(b, x, z); time.sleep(1.5); leave(b); time.sleep(.5)
    print("   guest single", [l[:150] for l in log("B", "guest -> host build:")][-1:])
single(72, 30, -60, 1); single(72, 45, -75, 1)
guest("5 after the guest built rotated", centers[0])
single(72, 10, -80, 2)
guest("6 after rotated twice", centers[2])
# the host's own preview was turned
a.cmd("cmd ConstructionSelectCommand param 72"); time.sleep(.8)
for _ in range(1): a.cmd("cmd ConstructionRotateCommand param 1 late"); time.sleep(.4)
leave(a)
guest("7 host turned its preview before", centers[4])
for l in log("A", "host built guest building"): print("  H", l[:120], l[-60:])
print(res)
for l in log("A", "guest building point")[-20:]: print("  H", l[:150])
