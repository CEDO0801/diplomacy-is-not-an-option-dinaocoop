"""Training by the GUEST: the guest builds a barracks (113) on "test 1", the host finishes it (fast forward), then the
guest selects its barracks and trains a unit (66): the host's barracks must get the training queue entry, and the
guest's barracks should show it too. Local TCP, A = host, B = guest. Short output."""
import subprocess, sys, time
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
for d in (a,):  # enough resources for barracks + training on the host (the guest's bar follows by the mirror)
    for st, v in (("FoodStorage", 200), ("WoodStorage", 400), ("StoneStorage", 400)):
        i = d.cmd(f"find {st} 1")["ids"]
        if i: d.cmd(f"set {i} {st} stored {v}")
def ids(d): return set(d.cmd("find Barraks 10")["ids"].split())
ba, bb = ids(a), ids(b)
for sx, sy in [(620, 350), (680, 350), (620, 300), (560, 350), (700, 420), (540, 420), (760, 330), (480, 330)]:
    b.cmd("cmd ConstructionSelectCommand param 113"); time.sleep(0.6)
    b.cmd(f"mouse {sx} {sy}"); time.sleep(0.4)
    b.click(0, sx, sy); time.sleep(1.5); b.click(1, sx, sy); time.sleep(1.5)
    if ids(a) - ba: break
b.cmd("virtual off"); time.sleep(2)
na, nb = list(ids(a) - ba), list(ids(b) - bb)
print("barracks placed host", na, "guest", nb)
if not na or not nb: raise SystemExit("FAIL: barracks not placed")
ha, hb = na[0], nb[0]
a.cmd("timecmd 5")
for _ in range(120):
    time.sleep(2)
    if "InConstruction" not in a.cmd(f"comps {ha}")["comps"]: break
a.cmd("timecmd 3"); time.sleep(4)
print("built: host", "InConstruction" not in a.cmd(f"comps {ha}")["comps"], "guest", "InConstruction" not in b.cmd(f"comps {hb}")["comps"])
b.cmd(f"tag {hb} + Selected"); time.sleep(1.5)
print("guest trainstate", b.cmd("trainstate 66")["state"][:300])
b.cmd("cmd UnitTrainCommand param 66 late"); time.sleep(3)
applied = [l.strip()[19:200] for l in open(HOSTLOG, encoding="utf-8", errors="replace") if "UnitTrainCommand" in l and "applied" in l]
print("host:", applied[-1:] or "not applied")
time.sleep(1); qa, qb = a.cmd(f"queue {ha}"), b.cmd(f"queue {hb}")
st = b.cmd("trainstate")["state"]; print("guest panel state:", st[:st.find("barracksShop")])
b.cmd("shot D:/coop-test/dinao/logs/train_guest.png")
print("queue host", qa.get("queue", qa.get("error")), "| guest", qb.get("queue", qb.get("error")))
b.cmd(f"tag {hb} - Selected")
ok = bool(applied) and qa.get("count", 0) >= 1 and qb.get("count", 0) == qa.get("count", 0)
errs = [l.strip()[:160] for p in (HOSTLOG, guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
print("errors:", len(errs), errs[:2]); print("PASS" if ok and not errs else "FAIL")
