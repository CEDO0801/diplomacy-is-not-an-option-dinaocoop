"""Playtest 0.2.3 #13: the guest draws walls while the host moves its mouse. All pieces must exist on both sides, none
may stay only on the guest; then the red preview (screenshots on both). Local TCP, A = host, B = guest."""
import threading, time
from start_pair import start
from drv import wait_port
from place import pos
a, b = start()
for st in ("WoodStorage", "StoneStorage", "IronStorage", "FoodStorage"):
    for i in a.cmd(f"find {st} 20").get("ids", "").split(): a.cmd(f"set {i} {st} stored 5000")
time.sleep(2)
stop = False
a2 = wait_port(47811, 20)


def wiggle():
    n = 0
    while not stop:
        n += 1
        a2.cmd(f"mouse {300 + (n * 37) % 700} {200 + (n * 23) % 350}"); time.sleep(0.03)


th = threading.Thread(target=wiggle); th.start()


def table(d):
    prev = set(d.cmd("find CurrentBuildingForConstruction 100")["ids"].split())
    out = {}
    for i in d.cmd("find BuildingBase 900")["ids"].split():
        if i in prev: continue
        if "Unity.Entities.Disabled" in d.cmd(f"comps {i}").get("comps", ""): continue
        try: p = pos(d, i)
        except Exception: continue
        v = d.cmd(f"get {i} ObjectId").get("value", "")
        out[(round(p[0], 1), round(p[1], 1), v[:12])] = i
    return out


t0 = table(a)
for k, (p1, p2) in enumerate((((560, 340), (680, 340)), ((600, 400), (690, 380)))):
    b.cmd("cmd ConstructionSelectCommand param 171"); time.sleep(0.8)
    b.click(0, *p1); time.sleep(0.6)
    b.cmd(f"mouse {p2[0]} {p2[1]}"); time.sleep(0.4)
    b.click(0, *p2); time.sleep(0.5)
    b.click(0, *p2); time.sleep(0.15); b.click(0, *p2); time.sleep(3)
    b.click(1, *p2); time.sleep(1.5); b.click(1, *p2); time.sleep(0.5)
    ta, tb = table(a), table(b)
    print(f"wall {k}: host new {len(set(ta) - set(t0))}, only host {len(set(ta) - set(tb))}, only guest {len(set(tb) - set(ta))}", flush=True)
stop = True; th.join()
ta, tb = table(a), table(b)
new = len(set(ta) - set(t0))
print("previews left guest:", b.cmd("find CurrentBuildingForConstruction 100").get("count"))
print("sample new:", sorted(set(ta) - set(t0))[:4])
ok = new >= 4 and not set(ta) ^ set(tb)
for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace"):
    if "guest -> host wall" in l: print(l.strip()[19:200])
print("PASS" if ok else "FAIL")
# red preview over a finished building of the mirror: the guest's own game must refuse (warning), not the host
L = "D:/coop-test/dinao/B/BepInEx/dinao_coop.log"
def last(): return [l.strip()[19:150] for l in open(L, encoding="utf-8", errors="replace") if "guest build click" in l or "guest -> host build:" in l][-1:]
w = sorted(set(ta) - set(t0))[0]; s = b.cmd(f"toscreen {w[0]} 0 {w[1]}")
b.cmd("cmd ConstructionSelectCommand param 91"); time.sleep(0.8)
b.cmd("mouse 620 300"); time.sleep(0.4); b.cmd(f"mouse {int(s['x'])} {int(s['y'])}"); time.sleep(0.8)
b.cmd("shot D:/coop-test/dinao/logs/red_guest.png"); time.sleep(1)
b.click(0, int(s['x']), int(s['y'])); time.sleep(1)
print("click on wall:", last())
print("PREVIEW PASS" if last() and "place False" in last()[0] else "PREVIEW FAIL")
