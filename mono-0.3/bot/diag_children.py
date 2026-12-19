"""Crash hunt: dead or unlinked entries in Child buffers on host and guest while building, demolishing, fighting."""
import time
from start_pair import start
from place import place, ids
a, b = start()
def chk(label):
    for n, d in (("host", a), ("guest", b)):
        r = d.cmd("childcheck"); print(f"{label:22s} {n}: children {r['children']} dead {r['dead']} nolink {r['nolink']} {r['list'][:400]}", flush=True)
chk("start")
for st in ("WoodStorage", "StoneStorage", "IronStorage", "FoodStorage", "MoneyStorage"):
    for i in a.cmd(f"find {st} 20").get("ids", "").split(): a.cmd(f"set {i} {st} stored 5000")
time.sleep(2)
spots = [(x, y) for y in range(200, 520, 45) for x in range(400, 960, 60)]
hs = []
for o in (113, 91, 87, 72):
    h = place(a, b, obj=o, spots=spots); hs.append(h); print("placed", o, h); chk(f"after {o}")
a.cmd("timecmd 5"); time.sleep(45); a.cmd("timecmd 3"); chk("built")
b.cmd("cmd ConstructionSelectCommand param 171"); time.sleep(.8)
for x, y in ((560, 340), (680, 340)): b.click(0, x, y); time.sleep(.7)
b.click(0, 680, 340, hold=.04); time.sleep(.06); b.click(0, 680, 340, hold=.04); time.sleep(4); b.click(1, 640, 360); b.click(1, 640, 360); b.cmd("virtual off")
a.cmd("timecmd 5"); time.sleep(25); a.cmd("timecmd 3"); chk("walls")
for h in hs[1:]:
    if h: a.cmd(f"tag {h} + Selected"); time.sleep(.5); a.cmd("cmd BuildingDestroyCommand late"); time.sleep(3); chk("demolish")
print(a.cmd("clonemany enemy 60")) ; time.sleep(8); chk("enemies")
a.cmd("timecmd 5"); time.sleep(60); a.cmd("timecmd 3"); chk("fight")
