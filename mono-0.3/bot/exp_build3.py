"""Single copy A: read the buildable ObjectIds, select the first ones, place with the virtual mouse next to the base,
report whether a building was added. Short output."""
import time

from common import boot

a = boot(47811, "test 1")
time.sleep(2)
r = a.cmd("shop")
print("shop:", r.get("error", ""))
print("ids:", r.get("ids", "")[:900])
ids = [x.split(":")[0] for x in r.get("ids", "").split()]
print("candidate ObjectIds:", ids[:30])
sp = a.cmd("toscreen 14 0 15")
for obj in ids[:4]:
    before = a.cmd("find BuildingBase 2000")["count"]
    a.cmd(f"cmd ConstructionSelectCommand param {obj}")
    time.sleep(0.8)
    a.click(0, sp["x"], sp["y"])
    time.sleep(1.0)
    a.click(1, sp["x"], sp["y"])
    time.sleep(1.0)
    after = a.cmd("find BuildingBase 2000")["count"]
    print(f"obj {obj}: BuildingBase {before} -> {after}")
    if after > before:
        break
a.cmd("virtual off")
