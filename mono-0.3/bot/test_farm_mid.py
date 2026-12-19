"""0.2.7 playtest #1, the owner's exact case: the guest is placing a farm's fields while the host demolishes another farm
the guest built (site and finished). The guest must live and finish its farm. Then both destroy several. A host, B guest."""
import time, sys
from start_pair import start
from place import pos
a, b = start(); a.cmd("res 9000"); time.sleep(2)
res = {}
def alive():
    try: return bool(b.cmd("status").get("scene"))
    except Exception: return False
def ids(d, comp):
    pre = set(d.cmd("find CurrentBuildingForConstruction 100")["ids"].split())
    return [i for i in d.cmd(f"find {comp} 200")["ids"].split() if i not in pre and "Unity.Entities.Disabled" not in d.cmd(f"comps {i}").get("comps", "")]
def sent(): return sum("guest -> host farm" in l for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace"))
def prev(d): return len(d.cmd("find CurrentBuildingForConstruction 100")["ids"].split())
spots = [(x, y) for y in range(420, 560, 22) for x in range(560, 900, 30)]
CAMS = [(0, 0), (55, -15), (-55, 20), (20, 60), (-20, -60), (60, 45), (-60, -40)]
def farm(until_prev=None, hook=None, first=0):
    n0 = sent()
    for cx, cz in CAMS[first:] + CAMS[:first]:
        print("  camera", cx, cz, flush=True); b.cmd(f"campos {cx} {cz}"); time.sleep(.8)
        b.cmd("cmd ConstructionSelectCommand param 89"); time.sleep(.8)
        for sx, sy in spots + spots[::2]:
            b.cmd(f"mouse {sx} {sy}"); time.sleep(.15); b.click(0, sx, sy, hold=.06); time.sleep(.2)
            if sent() > n0: time.sleep(5); return True
            if hook and prev(b) >= until_prev: hook(); hook = None
        for _ in range(9): b.click(1, 640, 400); time.sleep(.25)
    return False
b.cmd("cmd CameraTownHallFocusCommand late"); time.sleep(2)
def kill(d, t):
    d.cmd(f"tag {t} + Selected"); time.sleep(.6); d.cmd("cmd BuildingDestroyCommand late"); time.sleep(1.2)
    try: d.cmd(f"tag {t} - Selected")
    except Exception: pass
old = set(ids(a, "Farm"))
b.cmd("res 9000"); res["first farm"] = farm(); f1 = [f for f in ids(a, "Farm") if f not in old]; print("farm 1", f1)
done = []
def hook(): kill(a, f1[0]); done.append(prev(b)); print("host demolished farm 1 while the guest had", done, "previews")
res["second farm"] = farm(4, hook, 1); time.sleep(3)
res["alive 1"] = alive(); now = [f for f in ids(a, "Farm") if f not in old]; print("farms now host", now, "guest", len(ids(b, "Farm")) if alive() else "DEAD")
res["farm 2 built"] = len(now) == 1 and now[0] not in f1 and bool(done)
if alive():
    # guest places some fields and cancels its own unfinished farm
    b.cmd("cmd ConstructionSelectCommand param 89"); time.sleep(.8)
    for sx, sy in spots[:60]:
        b.cmd(f"mouse {sx} {sy}"); time.sleep(.12); b.click(0, sx, sy, hold=.06); time.sleep(.18)
        if prev(b) >= 3: break
    for _ in range(8): b.click(1, 640, 400); time.sleep(.4)
    time.sleep(2); res["alive 4"] = alive(); print("previews after cancelling", prev(b))
print(res); print("PASS" if all(res.values()) else "FAIL")
