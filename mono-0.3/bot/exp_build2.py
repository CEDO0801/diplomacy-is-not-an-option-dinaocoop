"""Experiment (single copy A): build through command entities. Select the type of an existing building, move the
preview next to it, build, cancel. Reports building counts and in-game screenshots."""
import time

from common import boot
from drv import Driver

SHOTS = "D:/coop-test/dinao/logs/shots"
a = boot(47811, "test 1")
time.sleep(2)


def count(t):
    return a.cmd(f"find {t} 1000").get("count")


ids = a.cmd("find ConstructionTime 20").get("ids", "").split()
types = {}
for i in ids:
    v = a.cmd(f"get {i} ObjectId").get("value", "")
    p = a.cmd(f"pos {i}").get("pos", "")
    types[i] = (v, p)
print("existing buildings:", types)
src = ids[0]
obj = int(types[src][0].split("=")[1].split(";")[0])
x, z = (float(v) for v in types[src][1].split("=")[1].split(","))
before = (count("ConstructionTime"), count("BuildingBase"))
print("select", a.cmd(f"cmd ConstructionSelectCommand param {obj}"))
time.sleep(0.7)
print("move", a.cmd(f"cmd ConstructionMoveCommand pos {x + 12} {z}"))
time.sleep(0.7)
a.cmd(f"shot {SHOTS}/build2-ghost.png")
time.sleep(0.5)
print("build", a.cmd("cmd ConstructionBuildCommand"))
time.sleep(1.0)
print("cancel", a.cmd("cmd ConstructionCancelCommand"))
time.sleep(1.5)
after = (count("ConstructionTime"), count("BuildingBase"))
a.cmd(f"shot {SHOTS}/build2-after.png")
print("ConstructionTime/BuildingBase before", before, "after", after)
log = [l.strip()[:200] for l in open("D:/coop-test/dinao/A/BepInEx/dinao_probe.log", encoding="utf-8", errors="replace")
       if "driver: Construction" in l or ("NEW" in l and "Construction" in l)]
print("\n".join(log[-10:]))
