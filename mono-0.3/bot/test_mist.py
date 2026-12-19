"""#16 green mist (corpseSmellPrefab) over corpses equal on both; #3 cancelled wall line; #1 several blueprints at once."""
import time
from start_pair import start
from place import place, pos
a, b = start()
a.cmd("res 3000"); time.sleep(1)
EFF = "304 149 148 151 153 156 155 372 371 374 598094009 1006598454"
def eff(d): return sorted(d.cmd("objcount " + EFF)["list"].split())
# --- wall line cancelled with right click, then a new wall elsewhere
def pieces(d): return {tuple(round(x) for x in pos(d, i)) for i in d.cmd("find SectionBuilding 500")["ids"].split() if "CurrentBuilding" not in d.cmd(f"comps {i}")["comps"]}
p0 = pieces(a)
b.cmd("cmd ConstructionSelectCommand param 171"); time.sleep(.8)
b.click(0, 560, 340); time.sleep(.6); b.cmd("mouse 600 340"); time.sleep(.3)
b.click(1, 600, 340); time.sleep(.8)                      # cancel the line (one point)
print("previews after cancel", b.cmd("find CurrentBuildingForConstruction 50").get("count"))
b.cmd("cmd ConstructionSelectCommand param 171"); time.sleep(.8)
b.click(0, 620, 400); time.sleep(.6); b.cmd("mouse 660 400"); time.sleep(.3); b.click(0, 690, 400); time.sleep(.6)
b.click(0, 690, 400, hold=.04); time.sleep(.06); b.click(0, 690, 400, hold=.04); time.sleep(4)
for _ in range(2): b.click(1, 640, 360); time.sleep(.4)
new = pieces(a) - p0
print("wall pieces", len(new), sorted(new)); print([l.strip()[19:160] for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if "guest -> host wall" in l])
# --- mist: unburied dead
cit = [i for i in a.cmd("find Citizen 60")["ids"].split()][:12]
for c in cit: a.cmd(f"set {c} Health currentHealth 0")
time.sleep(3); print("dead host/guest", a.cmd("census")["counts"], "|", b.cmd("census")["counts"])
a.cmd("timecmd 5")
for k in range(8):
    time.sleep(20); ea, eb = eff(a), eff(b); print("effects host", len(ea), ea[:5], "guest", len(eb), eb[:5], flush=True)
    if len(ea) >= 3: break
a.cmd("timecmd 3"); time.sleep(2); ea, eb = eff(a), eff(b)
print("final", len(ea), len(eb), "equal", ea == eb)
if ea:
    x, z = ea[0].split("@")[1].split(",")
    for d, n in ((a, "host"), (b, "guest")):
        d.cmd(f"cmd CameraInstantMoveToPositionCommandData pos {x} {z} late")
    time.sleep(1); s = b.cmd(f"toscreen {x} 0 {z}"); print(s)
    a.cmd("shot D:/coop-test/dinao/logs/mist_host.png"); b.cmd("shot D:/coop-test/dinao/logs/mist_guest.png"); time.sleep(1.5)
print("MIST", "PASS" if ea and ea == eb else "FAIL")
