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
import threading
from drv import wait_port
a2 = wait_port(47811, 20); stop = False
def wiggle():
    n = 0
    while not stop:
        n += 1; a2.cmd(f"mouse {300 + (n * 37) % 700} {200 + (n * 23) % 350}"); time.sleep(0.03)
th = threading.Thread(target=wiggle); th.start()
ba = ids(a)
b.cmd("cmd ConstructionSelectCommand param 89"); time.sleep(0.8)
spots = [(x, y) for y in range(420, 560, 22) for x in range(560, 900, 30)]
stage = prev(); done = False; placed = []
for n in range(2):
    for sx, sy in spots:
        b.cmd(f"mouse {sx} {sy}"); time.sleep(0.16); b.click(0, sx, sy, hold=0.06); time.sleep(0.22)
        p = prev()
        if p != stage: placed.append((sx, sy, p)); stage = p
        if glog("guest -> host farm"): done = True; break
    if done: break
time.sleep(4); stop = True; th.join()
print("placed", placed, "sent", [l[:400] for l in glog("guest -> host farm")])
time.sleep(6); b.cmd("virtual off")
na, nb = ids(a) - ba, None
print("host new buildings", len(na), "guest previews left", prev(), "host previews", a.cmd("find CurrentBuildingForConstruction 50").get("count"))
for l in open("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace"):
    if "host built guest building" in l or "NOT built" in l: print(l.strip()[19:200])
a.cmd("timecmd 5"); time.sleep(50); a.cmd("timecmd 3"); time.sleep(3)
from collections import Counter
def kinds(d): return Counter((d.cmd(f"get {i} ObjectId").get("value", "")[:10], "InConstruction" in d.cmd(f"comps {i}").get("comps", "")) for i in ids(d))
ka, kb = kinds(a), kinds(b)
print("host/guest kinds equal", ka == kb, dict(ka - kb), dict(kb - ka), "farm", {k: v for k, v in ka.items() if "89" in k[0]})
print("PASS" if done and len(na) >= 2 and ka == kb and prev() == 0 else "FAIL")
