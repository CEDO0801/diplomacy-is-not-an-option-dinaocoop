"""#1: double click on a blueprint selects all blueprints of that type (host and guest), the guest destroys them all; none
may stay on the guest."""
import time
from start_pair import start
from place import place, pos
a, b = start()
a.cmd("res 3000"); time.sleep(1); 

b.cmd("cmd ConstructionSelectCommand param 171"); time.sleep(.8)
b.click(0, 560, 340); time.sleep(.6); b.cmd("mouse 600 340"); time.sleep(.3); b.click(0, 680, 340); time.sleep(.6)
b.click(0, 680, 340, hold=.04); time.sleep(.06); b.click(0, 680, 340, hold=.04); time.sleep(3)
for _ in range(2): b.click(1, 640, 360); time.sleep(.4)
a.cmd("timecmd 1"); time.sleep(1)
def cons(d): return [i for i in d.cmd("find InConstruction 60")["ids"].split() if "CurrentBuilding" not in d.cmd(f"comps {i}")["comps"]]

def tab(d):
    o = {}
    for i in d.cmd("find SectionBuilding 300")["ids"].split():
        c = d.cmd(f"comps {i}")["comps"]
        if "CurrentBuilding" in c: continue
        o.setdefault(tuple(round(x, 1) for x in pos(d, i)), []).append((i, d.cmd(f"get {i} ObjectId")["value"][6:9], "InConstruction" in c, "Disabled" in c))
    return o
for k in range(4):
    ta, tb = tab(a), tab(b)
    bad = [p for p in set(ta) | set(tb) if sorted((x[1], x[2]) for x in ta.get(p, [])) != sorted((x[1], x[2]) for x in tb.get(p, []) if not x[3])]
    print("t", k * 3, "host", len(ta), "guest", len(tb), "bad", [(p, ta.get(p), tb.get(p)) for p in bad], flush=True)
    if not bad: break
    time.sleep(3)
if bad:
    for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace"):
        if "mirror" in l and ("spawned ObjectId" in l or "removal" in l or "record" in l) or "helper" in l: print("  G", l.strip()[:150])
    raise SystemExit(5)
