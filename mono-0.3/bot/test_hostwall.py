"""0.2.7 playtest #2: the host draws a wall (points set, not finished), the guest builds something; the host's line must
stay and be finished by the host. Then the same with two guest buildings, then #1.1: guest crash + rejoin, cursor and
spell circle of the guest must reach the host again. A host, B guest (tcp)."""
import time, sys
from start_pair import start, ps
from common import until
from drv import wait_port
from place import pos, ids
a, b = start(); a.cmd("res 9000"); time.sleep(2)
res = {}
A = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"
def log(s): return [l.strip()[19:] for l in open(A, encoding="utf-8", errors="replace") if s in l]
def prev(d): return len(d.cmd("find CurrentBuildingForConstruction 100")["ids"].split())
for d in (a, b): d.cmd("cmd CameraTownHallFocusCommand late")
time.sleep(1.5)
for rnd, (p0, p1, pts, builds) in enumerate((((560, 250), (640, 250), 1, 1), ((560, 440), (620, 440), 2, 2))):
    n0 = ids(a)
    a.cmd("cmd ConstructionSelectCommand param 171"); time.sleep(.8)
    a.click(0, *p0); time.sleep(.6)
    if pts == 2:
        a.cmd(f"mouse {p1[0]} {p1[1]}"); time.sleep(.4); a.click(0, *p1); time.sleep(.6); p1 = (p1[0], p1[1] - 50)
    a.cmd(f"mouse {p1[0]} {p1[1]}"); time.sleep(.6)
    before = prev(a); k0 = len(log("host's own wall line set up again")); g0 = len(log("host built guest building"))
    for k in range(builds):
        for sx, sy in [(700 + 40 * i, 330 + 30 * j) for i in range(4) for j in range(4)]:
            b.cmd("cmd ConstructionSelectCommand param 91"); time.sleep(.5); b.cmd(f"mouse {sx} {sy}"); time.sleep(.4); b.click(0, sx, sy); time.sleep(1.2); b.click(1, sx, sy); time.sleep(.5)
            if len(log("host built guest building")) > g0 + k: break
    time.sleep(2)
    after = prev(a); print(f"round {rnd}: host wall previews before {before} after {after}, guest buildings {len(log('host built guest building')) - g0}", log("set up again")[k0:])
    mid = ids(a) - n0
    a.click(0, *p1); time.sleep(.5); a.click(0, *p1); time.sleep(.15); a.click(0, *p1); time.sleep(3)
    a.click(1, *p1); time.sleep(.6); a.click(1, *p1); time.sleep(.6)
    new = ids(a) - n0 - mid
    def is_wall(d, i): return "SectionBuilding" in d.cmd(f"comps {i}").get("comps", "")
    w = [i for i in ids(a) - n0 if is_wall(a, i)]
    print("  wall pieces built by the host", len(w), "guest house(s)", len([i for i in mid if not is_wall(a, i)]))
    time.sleep(1); res[f"wall{rnd}"] = after == before and len(w) >= 2 and len(log("host built guest building")) - g0 >= builds
    b.cmd("virtual off")
# --- guest "crash" and rejoin
def view(d): return [x.split() for x in d.cmd("spellview")["list"].split("|") if x]
pid = a.cmd("prefabs 99")["prefabs"].split()[0].split("(")[0]; a.cmd(f"spawn {pid} -80 0 -80"); time.sleep(5); a.cmd("souls 50000"); time.sleep(1)
def circle(tag):
    r = {}
    for who, o, oth in (("guest", b, a), ("host", a, b)):
        o.cmd("mouse 620 350"); time.sleep(.3); o.cmd("cmd SpellTypeChangeCommand param 2 late"); time.sleep(1.5)
        r[who] = [x for x in view(oth)]; o.cmd("cmd SpellCancelCommand late"); time.sleep(1)
    print(tag, r); return bool(r["guest"]) and bool(r["host"])
time.sleep(60 if len(sys.argv) > 1 else 5)
res["circles before"] = circle("before")
ps(r"Get-Process DinaoQA-B -ErrorAction SilentlyContinue | Where-Object { $_.Path -like 'D:\coop-test\*' } | Stop-Process -Force -Confirm:$false"); time.sleep(8)
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
b = wait_port(47812, 180); until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest back", every=3); time.sleep(8)
res["circles after rejoin"] = circle("after rejoin")
print(res); print("PASS" if all(res.values()) else "FAIL")
