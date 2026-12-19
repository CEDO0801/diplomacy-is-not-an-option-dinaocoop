"""Playtest 0.2.4 #17: the guest places a farm and all its fields; the host must build it. A host, B guest (tcp)."""
import time, sys
from start_pair import start
from place import pos
a, b = start(sys.argv[1] if len(sys.argv) > 1 else "test 1")
print(a.cmd("res 3000")); time.sleep(2)
b.cmd("cmd CameraTownHallFocusCommand late"); time.sleep(2)
def ids(d):
    pre = set(d.cmd("find CurrentBuildingForConstruction 100")["ids"].split())
    return set(d.cmd("find BuildingBase 3000")["ids"].split()) - pre
def glog(s): return [l.strip()[19:] for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if s in l]
def prev(): return len(b.cmd("find CurrentBuildingForConstruction 50")["ids"].split())
for k in range(int(sys.argv[2]) if len(sys.argv) > 2 else 0): b.cmd("keydown S"); time.sleep(0.25); b.cmd("keyup S"); time.sleep(.2)
ba = ids(a); ok = 0
spots = [(x, y) for y in range(150, 640, 34) for x in range(330, 1000, 40)]
for farm in range(3):
    f0 = len(ids(a)); n0 = len(glog("guest -> host farm"))
    b.cmd("cmd ConstructionSelectCommand param 89"); time.sleep(0.8); stage = prev(); done = False; placed = []
    for n in range(2):
        for sx, sy in spots:
            b.cmd(f"mouse {sx} {sy}"); time.sleep(0.1); b.click(0, sx, sy, hold=0.05); time.sleep(0.14)
            p = prev()
            if p != stage: placed.append((sx, sy, p)); stage = p
            if len(glog("guest -> host farm")) > n0: done = True; break
        if done: break
    time.sleep(6); nn = len(ids(a)) - f0
    print("farm", farm, "sent", done, "placed", len(placed), "host new", nn, "previews left", prev()); ok += nn == 6
    for _ in range(3): b.click(1, 640, 360); time.sleep(.4)
for l in open("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace"):
    if "refused" in l or "guest building point" in l or "NOT built" in l: print("  H", l.strip()[19:190])
na = ids(a) - ba; done = ok >= 2
a.cmd("timecmd 5"); time.sleep(50); a.cmd("timecmd 3"); time.sleep(3)
from collections import Counter
def kinds(d): return Counter((d.cmd(f"get {i} ObjectId").get("value", "")[:10], "InConstruction" in d.cmd(f"comps {i}").get("comps", "")) for i in ids(d))
ka, kb = kinds(a), kinds(b)
print("host/guest kinds equal", ka == kb, dict(ka - kb), dict(kb - ka), "farm", {k: v for k, v in ka.items() if "89" in k[0]})
print("PASS" if done and len(na) >= 2 and ka == kb and prev() == 0 else "FAIL")
