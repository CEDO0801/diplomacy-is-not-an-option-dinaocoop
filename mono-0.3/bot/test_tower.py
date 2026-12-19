"""Towers by the GUEST: one on open ground, one on a finished wall (towers snap onto the wall's tower places).
Builds a wall first (guest gesture, test_wall), fast-forwards until it is built. Host and guest must get the
same towers. Local TCP, A = host, B = guest."""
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
for st in ("WoodStorage", "StoneStorage", "IronStorage"):
    i = a.cmd(f"find {st} 1")["ids"]
    if i: a.cmd(f"set {i} {st} stored 400")
# wall: start, double-click end
b.cmd("cmd ConstructionSelectCommand param 171"); time.sleep(0.8)
b.cmd("mouse 560 340"); time.sleep(0.3); b.click(0, 560, 340); time.sleep(0.8)
for x in (600, 640, 680): b.cmd(f"mouse {x} 340"); time.sleep(0.15)
b.click(0, 680, 340); time.sleep(0.8)
b.click(0, 680, 340, hold=0.04); time.sleep(0.06); b.click(0, 680, 340, hold=0.04); time.sleep(2)
b.click(1, 640, 360); time.sleep(0.5); b.click(1, 640, 360); time.sleep(0.5)
a.cmd("timecmd 5")
for _ in range(90):
    time.sleep(2)
    if a.cmd("find InConstruction 500")["count"] == 0: break
a.cmd("timecmd 3"); time.sleep(3)
def towers(d):
    n = 0
    for e in d.cmd("find BuildingBase 3000")["ids"].split():
        v = d.cmd(f"get {e} ObjectId").get("value", "")
        if any(f"value={t};" in v for t in (108, 109, 110, 123)):
            c = d.cmd(f"comps {e}").get("comps", "")
            if "CurrentBuildingForConstruction" not in c and "Unity.Entities.Disabled" not in c: n += 1
    return n
t0 = (towers(a), towers(b)); print("towers before host/guest", t0)
import re
def wpos(d, e):
    v = d.cmd(f"get {e} Translation")["value"].replace("float3", "")
    return [float(t) for t in re.findall(r"-?\d+(?:\.\d+)?(?:E-?\d+)?", v)[:3]]
piece = None
for e in b.cmd("find SectionBuilding 1000")["ids"].split():
    c = b.cmd(f"comps {e}")["comps"]
    if "CurrentBuildingForConstruction" not in c and "value=168;" in b.cmd(f"get {e} ObjectId").get("value", ""): piece = e; break
px, py, pz = wpos(b, piece)
res = []
for name, (wx, wz) in (("on the wall", (px, pz)), ("open ground", (px - 10, pz + 10))):
    before = towers(a)
    s2 = b.cmd(f"toscreen {wx} {py} {wz}"); sx, sy = int(s2["x"]), int(s2["y"])
    b.cmd("cmd ConstructionSelectCommand param 108"); time.sleep(0.8)
    b.cmd(f"mouse {sx - 20} {sy}"); time.sleep(0.3); b.cmd(f"mouse {sx} {sy}"); time.sleep(0.6)
    b.click(0, sx, sy); time.sleep(2)
    b.click(1, sx, sy); time.sleep(0.5); b.click(1, sx, sy); time.sleep(1.5)
    ta, tb = towers(a), towers(b)
    print(f"{name} at world {wx:.1f},{wz:.1f} screen {sx},{sy}: host {before} -> {ta}, guest {tb}")
    res.append(ta > before and ta == tb)
b.cmd("virtual off")
b.cmd("shot D:/coop-test/dinao/logs/tower_guest.png"); a.cmd("shot D:/coop-test/dinao/logs/tower_host.png")
print("guest log:", [l.strip()[19:170] for l in open(guest_log(), encoding="utf-8", errors="replace") if "build" in l][-3:])
errs = [l.strip()[:160] for p in (HOSTLOG, guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
print("errors:", len(errs), errs[:2]); print("PASS" if all(res) and not errs else "FAIL")
