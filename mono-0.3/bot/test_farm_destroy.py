"""0.2.7 playtest #1: guest crashes when a farm built during the session is destroyed. A host, B guest (tcp)."""
import time, sys, subprocess
from start_pair import start
from place import pos
mode = sys.argv[1] if len(sys.argv) > 1 else "host"   # who destroys
built = len(sys.argv) > 2 and sys.argv[2] == "built"
a, b = start(); a.cmd("res 5000"); time.sleep(2)
def alive():
    try: return bool(b.cmd("status").get("scene"))
    except Exception: return False
def ids(d, comp):
    pre = set(d.cmd("find CurrentBuildingForConstruction 100")["ids"].split())
    return [i for i in d.cmd(f"find {comp} 200")["ids"].split() if i not in pre and "Unity.Entities.Disabled" not in d.cmd(f"comps {i}").get("comps", "")]
def sent(): return sum("guest -> host farm" in l for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace"))
b.cmd("cmd CameraTownHallFocusCommand late"); time.sleep(2)
fa = set(ids(a, "Farm")); n0 = sent()
b.cmd("cmd ConstructionSelectCommand param 89"); time.sleep(0.8)
for sx, sy in [(x, y) for y in range(420, 560, 22) for x in range(560, 900, 30)] * 2:
    b.cmd(f"mouse {sx} {sy}"); time.sleep(0.16); b.click(0, sx, sy, hold=0.06); time.sleep(0.22)
    if sent() > n0: break
time.sleep(6); b.cmd("virtual off"); b.cmd("cmd ConstructionCancelCommand late")
new = [f for f in ids(a, "Farm") if f not in fa]; print("new farms on host", new)
if not new: print("FAIL no farm"); sys.exit()
f = new[0]; p = pos(a, f)
if built:
    a.cmd("timecmd 5"); time.sleep(60); a.cmd("timecmd 3"); time.sleep(2)
g = next((i for i in ids(b, "Farm") if all(abs(u - v) < 1 for u, v in zip(pos(b, i), p))), None)
print("guest farm", g, "fields host", a.cmd(f"get {f} FarmFieldElement"), "guest", b.cmd(f"get {g} FarmFieldElement"))
flds = ids(a, "FarmField"); print("host fields", len(flds), "guest", len(ids(b, "FarmField")))
d, t = (a, f) if mode == "host" else (b, g)
d.cmd(f"tag {t} + Selected"); time.sleep(.6); d.cmd("cmd BuildingDestroyCommand late"); time.sleep(1.5)
if mode == "host": d.cmd(f"tag {t} - Selected")
ok = True
for _ in range(10):
    time.sleep(1)
    if not alive(): ok = False; break
if ok:
    print("after: farms host/guest", len(ids(a, "Farm")), len(ids(b, "Farm")), "fields", len(ids(a, "FarmField")), len(ids(b, "FarmField")))
    ok = len(ids(a, "Farm")) == len(ids(b, "Farm")) and len(ids(a, "FarmField")) == len(ids(b, "FarmField")) and f not in ids(a, "Farm")
else: print("GUEST CRASHED")
print("PASS" if ok else "FAIL")
