"""#2: no free workers on the host -> the guest's own game refuses the building (its message), nothing is sent."""
import time
from start_pair import start
a, b = start()
a.cmd("res 3000"); time.sleep(1)
L = "D:/coop-test/dinao/B/BepInEx/dinao_coop.log"
def last(): return [l.strip()[19:130] for l in open(L, encoding="utf-8", errors="replace") if "guest build click" in l or "guest -> host build:" in l][-1:]
def tryit(label):
    for sx, sy in ((620, 350), (680, 350), (620, 300), (560, 350)):
        b.cmd("cmd ConstructionSelectCommand param 72"); time.sleep(.6); b.cmd(f"mouse {sx-30} {sy}"); time.sleep(.3); b.cmd(f"mouse {sx} {sy}"); time.sleep(.4)
        b.click(0, sx, sy); time.sleep(.8); r = last(); b.cmd("shot D:/coop-test/dinao/logs/workers.png"); time.sleep(.5); b.click(1, sx, sy); time.sleep(.5)
        print(label, r)
        if r and ("place True" in r[0] or "host build" in r[0]): return r[0]
    return ""
print("people price test; unemployed", a.cmd("find Unemployed 99").get("count"), b.cmd("find Unemployed 99").get("count"))
r1 = tryit("with workers")
for _ in range(3):
    for i in (a.cmd("find Unemployed 99").get("ids") or "").split(): a.cmd(f"tag {i} - Unemployed")
    time.sleep(1.2)
print("unemployed now", a.cmd("find Unemployed 99").get("count"), b.cmd("find Unemployed 99").get("count"))
r2 = tryit("without")
print("PASS" if "host build" in r1 and "resources False" in r2 else "UNCLEAR")
