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
import random
random.seed(7)
def at(d, x, z):
    x += random.uniform(-4, 4); z += random.uniform(-4, 4)  # people do not click on grid centres
    d.cmd(f"campos {x} {z}"); time.sleep(.35)
    s = d.cmd(f"toscreen {x} 0 {z}"); sx, sy = int(s["x"]), int(s["y"])
    d.cmd(f"mouse {sx - 20} {sy}"); time.sleep(.12); d.cmd(f"mouse {sx} {sy}"); time.sleep(.25); d.click(0, sx, sy, hold=.06); time.sleep(.3)
def cand(cx, cz): return ([(cx, cz)] + [(cx + dx, cz + dz) for dz in range(-66, 67, 22) for dx in range(-66, 67, 22)]) * 3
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
    f0 = farms(); k = len(log("A", "refused")); s0 = len(log('B', 'guest -> host farm'))
    n = place(b, *c); time.sleep(6)
    ok = farms() - f0
    sent = len(log('B', 'guest -> host farm')) - s0
    print(f"{label}: guest placed {n}, sent {sent}, host farms +{ok}, refused {[l[:110] for l in log('A', 'refused')][k:]}", flush=True)
    res[label] = ok >= 1 if sent else None; leave(b)
guest("0 plain", centers[0])
print("host farm itself:", place(a, *centers[1]), farms()); leave(a)
guest("1 after host farm", centers[2])
print("host begins farm:", place(a, *centers[3], stop=3)); leave(a); print("   host previews", prev(a))
guest("2 after host cancelled", centers[4])
print("host begins farm and stays:", place(a, *centers[5], stop=2))
p0 = prev(a); guest("3 host in the middle of a farm", centers[6]); print("   host previews before/after", p0, prev(a)); res["host farm kept"] = prev(a) == p0; leave(a)
a.cmd("cmd ConstructionSelectCommand param 72"); time.sleep(1)
guest("4 host placing lumbermill", centers[7]); leave(a)
print(res)
for l in log("A", "guest building point")[-20:]: print("  H", l[:150])
