"""Playtest 0.3.0 #22 and #18. Part 1 (#22): the guest places a house and a wall with enough resources; the guest's
game must play a build sound for each (probe counter soundcount). Part 2 (#18): storages almost empty, the guest
draws a long wall it cannot pay; reports what stays on guest and host (pieces, previews, warnings).
Argument: "sound" | "poor" | "both" (default). A = host, B = guest, tcp. Log: logs/buildsoundwall.jsonl"""
import json, subprocess, sys, time
from common import boot, until, guest_log
from drv import wait_port
HOSTLOG = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"
OUT = "D:/coop-test/dinao/logs/buildsoundwall.jsonl"
part = sys.argv[1] if len(sys.argv) > 1 else "both"
WOOD = int(sys.argv[2]) if len(sys.argv) > 2 else 12
NPTS = int(sys.argv[3]) if len(sys.argv) > 3 else 5
WTYPE = int(sys.argv[4]) if len(sys.argv) > 4 else 171
def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()
def log(**kw):
    with open(OUT, "a", encoding="utf-8") as f: f.write(json.dumps(kw) + "\n")
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = boot(47811, "test 1"); b = wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in game", every=3)
time.sleep(8)
def store(n):
    for st in ("WoodStorage", "StoneStorage"):
        for i in a.cmd(f"find {st} 50")["ids"].split(): a.cmd(f"set {i} {st} stored {n}")
    time.sleep(2)
def pieces(d, previews=False):
    n = 0
    for e in d.cmd("find SectionBuilding 1000")["ids"].split():
        c = d.cmd(f"comps {e}").get("comps", "")
        if "Unity.Entities.Disabled" in c: continue
        if ("CurrentBuildingForConstruction" in c) == previews: n += 1
    return n
def wall(pts, before_finish=None, wtype=171):
    b.cmd(f"cmd ConstructionSelectCommand param {wtype}"); time.sleep(0.8)
    x0, y0 = pts[0]
    b.cmd(f"mouse {x0} {y0}"); time.sleep(0.3); b.click(0, x0, y0); time.sleep(0.8)
    for x1, y1 in pts[1:]:
        for k in range(1, 9): b.cmd(f"mouse {x0 + (x1 - x0) * k // 8} {y0 + (y1 - y0) * k // 8}"); time.sleep(0.1)
        b.click(0, x1, y1); time.sleep(0.8); x0, y0 = x1, y1
    if before_finish: before_finish()
    b.click(0, x0, y0, hold=0.04); time.sleep(0.06); b.click(0, x0, y0, hold=0.04); time.sleep(3)
def leave():
    b.click(1, 640, 360); time.sleep(0.5); b.click(1, 640, 360); b.cmd("virtual off"); time.sleep(1)
checks, res = {}, {}
if part in ("sound", "both"):
    store(400)
    s0 = b.cmd("soundcount")["build"]; h0 = a.cmd("soundcount")["build"]
    n0 = a.cmd("find BuildingBase 3000")["count"]
    for sx, sy in ((620, 350), (680, 350), (620, 300), (560, 350)):
        b.cmd("cmd ConstructionSelectCommand param 91"); time.sleep(0.6)
        b.cmd(f"mouse {sx} {sy}"); time.sleep(0.4); b.click(0, sx, sy); time.sleep(1.5); b.click(1, sx, sy); time.sleep(1.5)
        if a.cmd("find BuildingBase 3000")["count"] > n0: break
    b.cmd("virtual off"); time.sleep(1)
    s1 = b.cmd("soundcount")["build"]
    wall([(480, 420), (600, 420), (600, 400)]); leave()
    s2 = b.cmd("soundcount")["build"]; h2 = a.cmd("soundcount")["build"]
    res["sound"] = {"guest": [s0, s1, s2], "host": [h0, h2], "house built": a.cmd("find BuildingBase 3000")["count"] > n0}
    checks["house: guest hears a build sound"] = s1 > s0 and res["sound"]["house built"]
    checks["wall: guest hears a build sound"] = s2 > s1
if part in ("poor", "both"):
    # the real stock: the singletons CurrentWood/CurrentStone (ResourcesChangeTracker reads them), not the storages
    for t, n in (("CurrentWood", WOOD), ("CurrentStone", WOOD)):
        for i in a.cmd(f"find {t} 3")["ids"].split(): a.cmd(f"set {i} {t} valueContainer.value {n}")
    time.sleep(3)
    res["stock"] = {"host": a.cmd("restr")["res"][:24], "guest": b.cmd("restr")["res"][:24]}
    pa, pb = pieces(a), pieces(b)
    wa, wb = a.cmd("warncount"), b.cmd("warncount")
    pre = {}
    def snap():
        pre.update(host=pieces(a), guest=pieces(b), guest_previews=pieces(b, True), res=b.cmd("restr")["res"][:30])
        b.cmd("shot D:/coop-test/dinao/logs/wallpoor_guest_line.png")
    zz = [(150, 650), (1130, 650), (1130, 120), (150, 120), (150, 600)] if NPTS <= 5 else         [(150 + (i % 2) * 900, 650 - i * 45) for i in range(NPTS)]
    wall(zz, snap, WTYPE)
    res["poor line"] = pre
    st = {"after": {"host": pieces(a), "guest": pieces(b), "guest previews": pieces(b, True), "host previews": pieces(a, True)}}
    b.cmd("shot D:/coop-test/dinao/logs/wallpoor_guest.png")
    leave(); time.sleep(6)
    st["later"] = {"host": pieces(a), "guest": pieces(b), "guest previews": pieces(b, True), "host previews": pieces(a, True)}
    st["before"] = {"host": pa, "guest": pb}
    st["warn guest"] = [wb, b.cmd("warncount")]; st["warn host"] = [wa, a.cmd("warncount")]
    b.cmd("shot D:/coop-test/dinao/logs/wallpoor_guest_later.png")
    res["poor"] = st
    checks["poor wall: guest keeps no pieces the host lacks"] = st["later"]["guest"] == st["later"]["host"] and st["later"]["guest previews"] <= 1
    checks["poor wall: guest sees a warning"] = st["warn guest"][1]["price"] + st["warn guest"][1]["msg"] > wb["price"] + wb["msg"]
gl = [l.strip()[19:200] for l in open(guest_log(), encoding="utf-8", errors="replace") if "wall" in l or "sound" in l or "refused" in l or "ERROR" in l]
hl = [l.strip()[19:200] for l in open(HOSTLOG, encoding="utf-8", errors="replace") if "wall" in l or "refused" in l or "ERROR" in l]
ok = all(checks.values())
log(part=part, wood=WOOD, npts=NPTS, wtype=WTYPE, checks=checks, res=res, guest=gl[-8:], host=hl[-6:], ok=ok)
print(json.dumps(checks)); print(json.dumps(res)); print("B:", gl[-8:]); print("A:", hl[-6:]); print("PASS" if ok else "FAIL")
