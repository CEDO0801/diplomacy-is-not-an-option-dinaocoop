"""Wall by the GUEST (wall 171): click the start, click the end (the game's gesture). The host must build the same
wall segment (sections 168 + posts 171 under construction), the guest must show the same pieces (mirror) and must
not build its own. A second segment from the end point continues the wall. Local TCP, A = host, B = guest."""
import subprocess, time
from common import boot, until, guest_log
from drv import wait_port
HOSTLOG = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"
def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = boot(47811, "test 1"); b = wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in game", every=3)
time.sleep(8)
for st in ("WoodStorage", "StoneStorage"):
    i = a.cmd(f"find {st} 1")["ids"]
    if i: a.cmd(f"set {i} {st} stored 400")
time.sleep(1)
def pieces(d, previews=False):
    # wall pieces (SectionBuilding); previews = the construction mode's line (not built)
    n = 0
    for e in d.cmd("find SectionBuilding 1000")["ids"].split():
        c = d.cmd(f"comps {e}").get("comps", "")
        if "Unity.Entities.Disabled" in c: continue
        if ("CurrentBuildingForConstruction" in c) == previews: n += 1
    return n
pa, pb = pieces(a), pieces(b)
print("wall pieces before host", pa, "guest", pb)
b.cmd("cmd ConstructionSelectCommand param 171"); time.sleep(0.8)
# the game's gesture: click the start, click a middle point, double-click the end ("finish placing")
b.cmd("mouse 560 340"); time.sleep(0.3); b.click(0, 560, 340); time.sleep(0.8)
for x in (600, 640, 680): b.cmd(f"mouse {x} 340"); time.sleep(0.15)
b.click(0, 680, 340); time.sleep(0.8)
for y in (320, 300, 280): b.cmd(f"mouse 680 {y}"); time.sleep(0.15)
b.click(0, 680, 280); time.sleep(0.8)
pa1, pb1 = pieces(a), pieces(b)
print("before finishing: host", pa1, "guest", pb1, "| guest preview pieces", pieces(b, True))
b.click(0, 680, 280, hold=0.04); time.sleep(0.06); b.click(0, 680, 280, hold=0.04); time.sleep(4)
pa2, pb2 = pieces(a), pieces(b)
print("after double-click: host", pa2, "guest", pb2, "| guest preview pieces", pieces(b, True))
b.cmd("shot D:/coop-test/dinao/logs/wall_guest.png"); a.cmd("shot D:/coop-test/dinao/logs/wall_host.png")
b.click(1, 640, 360); time.sleep(0.5); b.click(1, 640, 360); b.cmd("virtual off")
walls = [l.strip()[19:180] for l in open(guest_log(), encoding="utf-8", errors="replace") if "wall" in l]
print("guest log:", walls[-3:])
time.sleep(2)
# until the host finished the wall: then the guest must have the same finished pieces (no gaps, no build markers)
a.cmd("timecmd 5")
for _ in range(90):
    time.sleep(2)
    if a.cmd("find InConstruction 500")["count"] == 0: break
a.cmd("timecmd 3"); time.sleep(4)
def kinds(d):
    k = {}
    for e in d.cmd("find SectionBuilding 1000")["ids"].split():
        c = d.cmd(f"comps {e}").get("comps", "")
        if "Unity.Entities.Disabled" in c or "CurrentBuildingForConstruction" in c: continue
        o = d.cmd(f"get {e} ObjectId").get("value", "").replace("value=", "").strip("; ")
        key = o + ("/building" if "InConstruction" in c else "")
        k[key] = k.get(key, 0) + 1
    return k
ka, kb = kinds(a), kinds(b)
print("finished wall: host", ka, "guest", kb)
ia, ib = a.cmd("find IndicatorReference 500")["count"], b.cmd("find IndicatorReference 500")["count"]
print("building icons host", ia, "guest", ib)
b.cmd("shot D:/coop-test/dinao/logs/wall_guest_done.png")
print("host previews left (host must not stay in wall mode):", pieces(a, True))
ok = ka == kb and ia == ib and pa1 == pa and pa2 > pa1 and pb2 == pa2 and pieces(a, True) == 0 and pieces(b, True) <= 1
errs = [l.strip()[:160] for p in (HOSTLOG, guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
print("errors:", len(errs), errs[:2]); print("PASS" if ok and not errs else "FAIL")
