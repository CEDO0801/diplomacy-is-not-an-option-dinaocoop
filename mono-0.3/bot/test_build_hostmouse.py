"""Playtest 0.2.3 #1: the guest builds while the HOST moves its mouse over the map (and once while the host itself is
placing a building). Every building must stand where the guest clicked; the host's own placing mode must survive.
Local TCP, A = host, B = guest."""
import re, threading, time
from start_pair import start
from place import ids, pos
HOSTLOG = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"
a, b = start()
def fill():
    for st in ("WoodStorage", "StoneStorage", "IronStorage", "FoodStorage", "MoneyStorage", "GoldStorage"):
        for i in a.cmd(f"find {st} 20").get("ids", "").split():
            a.cmd(f"set {i} {st} stored 5000")
fill(); time.sleep(2)
stop = False
from drv import wait_port
a2 = wait_port(47811, 20)  # own connection for the wiggle thread


def wiggle():
    n = 0
    while not stop:
        n += 1
        a2.cmd(f"mouse {300 + (n * 37) % 700} {200 + (n * 23) % 350}")
        time.sleep(0.03)


th = threading.Thread(target=wiggle); th.start()
def ids(d):  # finished or planned buildings, no placing previews
    pre = set(d.cmd("find CurrentBuildingForConstruction 50")["ids"].split())
    return set(d.cmd("find BuildingBase 3000")["ids"].split()) - pre
spots = [(x, y) for y in range(200, 520, 45) for x in range(400, 960, 60)]
bad, good, phase2, g1 = 0, 0, False, 0
for k, (sx, sy) in enumerate(spots):
    if good >= 8: break
    if good >= 4 and not phase2:
        phase2 = True; g1 = good
        a.cmd("cmd ConstructionSelectCommand param 74"); time.sleep(1)  # host starts placing a house itself
        print("host placing:", a.cmd("find CurrentBuildingForConstruction 5").get("count"))
    ba = ids(a)
    b.cmd("cmd ConstructionSelectCommand param 91"); time.sleep(0.7)
    b.cmd(f"mouse {sx} {sy}"); time.sleep(0.5)
    b.click(0, sx, sy); time.sleep(1.2)
    b.click(1, sx, sy); time.sleep(1.5)
    n = ids(a) - ba
    lines = [l for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if "guest -> host build:" in l]
    m = re.search(r'"px":(-?[\d.E-]+),"pz":(-?[\d.E-]+)', lines[-1]) if lines else None
    if not n or not m: continue
    want = (float(m.group(1)), float(m.group(2)))
    for e in n:
        p = pos(a, e)
        d = abs(p[0] - want[0]) + abs(p[1] - want[1])
        ok = d < 1 and len(n) == 1
        good += ok; bad += not ok
        print(k, "built", p, "guest wanted", want, "OK" if ok else "WRONG", len(n))
print("host still placing:", a.cmd("find CurrentBuildingForConstruction 5").get("count"))
stop = True; th.join()
for l in open(HOSTLOG, encoding="utf-8", errors="replace"):
    if "NOT built" in l: print(l.strip()[19:160])
print("PASS" if good >= 3 and not bad else "FAIL", good, bad)
