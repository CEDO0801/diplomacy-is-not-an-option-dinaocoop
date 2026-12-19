"""0.2.5: disband (#19), priority number (#10), spells twice + host's spell kept + effects (#8), green mist (#16)."""
import time, re, sys
from start_pair import start
from place import place, pos
a, b = start()
res = {}
print(a.cmd("res 3000")["ok"]); time.sleep(2)
b.cmd("cmd CameraTownHallFocusCommand late"); a.cmd("cmd CameraTownHallFocusCommand late"); time.sleep(2)
spots = [(x, y) for y in range(420, 560, 22) for x in range(560, 900, 30)]
# --- priority: three houses, queue equal, guest raises the last
hs = []
for _ in range(3):
    h = place(a, b, obj=91, spots=spots)
    if h: hs.append(h)
a.cmd("timecmd 0"); time.sleep(2)
def queue(d): return d.cmd("conq").get("q", "")
qa, qb = queue(a), queue(b); print("queue host", qa, "| guest", qb)
res["queue"] = len(qa.split()) == len(qb.split()) > 0
gb = {tuple(round(x) for x in pos(b, i)): i for i in b.cmd("find InConstruction 50")["ids"].split()}
last = gb.get(tuple(round(x) for x in pos(a, hs[-1]))) if hs else None
if last:
    b.cmd(f"tag {last} + Selected"); time.sleep(.8); b.cmd("cmd BuildingQueueUpCommand late"); time.sleep(2.5)
    qa, qb = queue(a), queue(b); print("after raise host", qa, "| guest", qb, "guest selstate", str(b.cmd("selstate"))[:200]); b.cmd(f"tag {last} - Selected")
    res["queue raise"] = qa.split()[:1] == [hs[-1]] and qb.split()[:1] == [last]
a.cmd("timecmd 3"); time.sleep(1)
# --- disband: guest selects its soldiers
import json
us = [i for i in b.cmd("find SquadMember 50").get("ids", "").split()] or [i for i in b.cmd("find ArmyUnit 50").get("ids", "").split()]
print("soldiers candidates", len(us))
n0 = a.cmd("units 1").get("count"), b.cmd("units 1").get("count")
b.drag(0, 560, 400, 760, 500, steps=8); time.sleep(1)
sel = b.cmd("find Selected 100")["ids"].split(); print("selected by box", len(sel))
m0 = a.cmd("find MoveHeading 5000").get("count")
b.cmd("cmd UnitDisbandCommand late"); time.sleep(4)
m1 = a.cmd("find MoveHeading 5000").get("count"); am = None
print("army host before/after", m0, m1, [l.strip()[19:150] for l in open("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if "Disband" in l][-1:])
res["disband"] = len(sel)
b.cmd("virtual off")
# --- spells
pid = a.cmd("prefabs 99")["prefabs"].split()[0].split("(")[0]; a.cmd(f"spawn {pid} -80 0 -80"); time.sleep(5); a.cmd("souls 3000"); time.sleep(1)
b.cmd("mouse 760 470"); time.sleep(.5)
a.cmd("cmd SpellTypeChangeCommand param 2 late"); time.sleep(1.2)
print("host spell", [x for x in a.cmd("gs CommonState")["state"].split() if "Spell" in x])
b.cmd("cmd SpellTypeChangeCommand param 3 late"); time.sleep(1.2)
for k in range(2):
    b.cmd("cmd SpellCastCommand late"); time.sleep(1.1)
    if k == 0: b.cmd("shot D:/coop-test/dinao/logs/summon_guest.png"); a.cmd("shot D:/coop-test/dinao/logs/summon_host.png")
    time.sleep(3)
    b.cmd("shot D:/coop-test/dinao/logs/summon2_guest.png"); a.cmd("shot D:/coop-test/dinao/logs/summon2_host.png"); time.sleep(8)
    print("cast", k, "guest target", b.cmd("find SpellTarget 3").get("count"), "host spell", [x for x in a.cmd("gs CommonState")["state"].split() if "Spell" in x], "units", a.cmd("find MoveHeading 5000").get("count"), b.cmd("find MoveHeading 5000").get("count"))
res["spell again"] = (b.cmd("find SpellTarget 3").get("count") or 0) >= 1
res["host spell kept"] = any("Heal" in x for x in a.cmd("gs CommonState")["state"].split())
b.cmd("cmd SpellTypeChangeCommand param 1 late"); time.sleep(1.0); b.cmd("cmd SpellCastCommand late")
for k in range(3): time.sleep(.5); b.cmd(f"shot D:/coop-test/dinao/logs/meteor{k}_guest.png"); a.cmd(f"shot D:/coop-test/dinao/logs/meteor{k}_host.png")
time.sleep(4)
print(res)
