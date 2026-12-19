"""The owner's sandbox game (join save): the guest places farms where the owner did (log of 2026-11-30)."""
import time
from start_pair import start
a, b = start("sandbox owner")
print(a.cmd("status").get("scene"), b.cmd("status").get("scene"), a.cmd("res 3000").get("ok")); time.sleep(2)
def log(c, s): return [l.strip()[19:] for l in open(f"D:/coop-test/dinao/{c}/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if s in l]
pts = [[(80.24, -34.85), (101.52, -34.10), (79.90, -16.51), (57.39, -16.03), (87.29, -57.29), (103.82, -55.66)],
       [(137.33, -49.46), (123.03, -32.23), (121.27, -54.51), (120.02, -76.50), (98.93, -74.73), (99.99, -54.26)]]
def prev(): return len(b.cmd("find CurrentBuildingForConstruction 50")["ids"].split())
def at(x, z):
    b.cmd(f"campos {x} {z}"); time.sleep(.35)
    s = b.cmd(f"toscreen {x} 0 {z}"); sx, sy = int(s["x"]), int(s["y"])
    b.cmd(f"mouse {sx - 20} {sy}"); time.sleep(.12); b.cmd(f"mouse {sx} {sy}"); time.sleep(.25); b.click(0, sx, sy, hold=.06); time.sleep(.3)
built = 0
for f, pp in enumerate(pts):
    n0 = len(log("B", "guest -> host farm")); c0 = a.cmd("find Farm 50").get("count") or 0
    b.cmd("cmd ConstructionSelectCommand param 89"); time.sleep(.9)
    cx, cz = pp[0]
    for x, z in list(pp) + [(cx + dx, cz + dz) for dx in range(-60, 61, 20) for dz in range(-60, 61, 20)]:
        at(x, z)
        if len(log("B", "guest -> host farm")) > n0: break
    time.sleep(6); c1 = a.cmd("find Farm 50").get("count") or 0; built += c1 > c0
    print("farm", f, [l[:120] for l in log("B", "guest -> host farm")][-1:], "previews", prev(), "farms on host", c0, c1)
    for _ in range(4): b.click(1, 300, 600); time.sleep(.4)
for l in log("A", "guest building") + log("A", "refused"): print("  H", l[:210])
print("PASS" if built == 2 else "FAIL")
