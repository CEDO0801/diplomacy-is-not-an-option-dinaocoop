"""Playtest 0.2.4 points: farm by the guest (#17), priority number (#10), unemployed (#2, #18), disband (#19),
cancelled wall line (#3), fast mouse (#1), spell twice + host spell kept (#8), effects (#8, #16). A host, B guest (tcp)."""
import re, sys, time
from start_pair import start
from place import pos
a, b = start(sys.argv[1] if len(sys.argv) > 1 else "test 1")
res = {}
def glog(): return [l.strip()[19:] for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace")]
def hlog(): return [l.strip()[19:] for l in open("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace")]
for st in ("WoodStorage", "StoneStorage", "IronStorage", "FoodStorage", "MoneyStorage", "GoldStorage"):
    for i in a.cmd(f"find {st} 20").get("ids", "").split(): a.cmd(f"set {i} {st} stored 5000")
time.sleep(2)
def ids(d):
    pre = set(d.cmd("find CurrentBuildingForConstruction 100")["ids"].split())
    return set(d.cmd("find BuildingBase 3000")["ids"].split()) - pre
# unemployed equal
ua, ub = a.cmd("find Unemployed 500").get("count") or 0, b.cmd("find Unemployed 500").get("count") or 0
print("unemployed host", ua, "guest", ub); res["unemployed"] = ua == ub
# fast mouse: click and move away at once
spots = [(x, y) for y in range(230, 480, 45) for x in range(430, 900, 60)]
built = lost = 0
for sx, sy in spots:
    if built >= 5: break
    ba = ids(a); n0 = len([l for l in glog() if "guest -> host build:" in l])
    b.cmd("cmd ConstructionSelectCommand param 91"); time.sleep(0.6)
    b.cmd(f"mouse {sx - 90} {sy - 60}"); time.sleep(0.25)
    b.cmd(f"mouse {sx} {sy}"); b.cmd("down 0"); b.cmd("up 0"); b.cmd(f"mouse {sx + 120} {sy + 80}")  # no waiting
    time.sleep(1.3); b.click(1, sx + 120, sy + 80); time.sleep(1.0)
    sent = len([l for l in glog() if "guest -> host build:" in l]) - n0
    if sent: built += bool(ids(a) - ba); lost += not (ids(a) - ba)
print("fast mouse: sent and built", built, "sent but lost", lost, [l[:170] for l in hlog() if "NOT built" in l][-2:]); res["fast mouse"] = built >= 3 and lost <= 1
# priority number
bl = [x for x in b.cmd("find InConstruction 50")["ids"].split()]
print("queue host/guest buffer:", a.cmd("find ConstructionQueueBuffer 2").get("count"))
# farm
farm = 0
fid = next((int(x.split(":")[0]) for x in a.cmd("buildables")["list"].split(";") if "farm" in x.lower() and not x.strip().endswith(":section")), None)
print("farm id", fid, [x for x in a.cmd("buildables")["list"].split(";") if "farm" in x.lower()][:6])
print({k: v for k, v in res.items()})
