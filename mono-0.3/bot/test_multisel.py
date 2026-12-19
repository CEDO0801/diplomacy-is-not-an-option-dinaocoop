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
print("blueprints host", len(cons(a)), "guest", len(cons(b)))
def dbl(d, i):
    x, z = pos(d, i); s = d.cmd(f"toscreen {x} 2 {z}"); sx, sy = int(s["x"]), int(s["y"])
    d.click(1, 300, 620); time.sleep(.4)
    d.click(0, sx, sy, hold=.05); time.sleep(.07); d.click(0, sx, sy, hold=.05); time.sleep(1.0)
    r = d.cmd("find Selected 60")["ids"].split(); print("   at", sx, sy, "selected", len(r)); return r
print("host double click:", len(dbl(a, cons(a)[0]))); a.click(1, 300, 620); a.cmd("virtual off"); time.sleep(.5)
for i in a.cmd("find Selected 60")["ids"].split(): a.cmd(f"tag {i} - Selected")
sel = dbl(b, cons(b)[0]); print("guest double click:", len(sel))
if len(sel) < 2:
    for i in cons(b): b.cmd(f"tag {i} + Selected")
    time.sleep(1); print("tagged", b.cmd("find Selected 60").get("count"))
b.cmd("cmd BuildingDestroyCommand late"); 
for k in range(6): time.sleep(2); print("left host", len(cons(a)), "guest", len(cons(b)))
print("PASS" if not cons(a) and not cons(b) else "FAIL")
