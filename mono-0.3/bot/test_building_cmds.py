"""Guest commands on BUILDINGS after a join by save transfer (entity ids differ between host and guest):
the guest selects a house and destroys it; the host must destroy the same house, and the command must arrive with
its selection mapped ("selection 1 (missing 0)"). Local TCP, A = host, B = guest. Short output."""
import subprocess
import sys
import time

from common import boot, until, guest_log
from drv import wait_port

SAVE = sys.argv[1] if len(sys.argv) > 1 else "test 1"
HOUSE = 91
HOSTLOG = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"


def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()


ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
print(ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'"))
print(ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'"))
a = boot(47811, SAVE)
b = wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in the host's game", every=3)
time.sleep(8)


def houses(d):
    ids = d.cmd("find BuildingBase 400").get("ids", "").split()
    out = []
    for i in ids:
        v = d.cmd(f"get {i} ObjectId").get("value", "")
        if f"value={HOUSE};" in v and "Unity.Entities.Disabled" not in d.cmd(f"comps {i}").get("comps", ""):
            out.append(i)  # hidden (disabled) = removed on the guest
    return out


ha, hb = houses(a), houses(b)
print(f"houses host {len(ha)} guest {len(hb)}")
if not hb:
    raise SystemExit("FAIL: no house on the guest")
target = hb[-1]
mark = sum(1 for _ in open(HOSTLOG, encoding="utf-8", errors="replace"))
b.cmd(f"tag {target} + Selected"); time.sleep(0.5)
b.cmd("cmd BuildingDestroyCommand late"); time.sleep(2)  # "late": made where a real click makes it; time.sleep(4)
b.cmd(f"tag {target} - Selected")
applied = [l.strip()[19:] for i, l in enumerate(open(HOSTLOG, encoding="utf-8", errors="replace")) if i >= mark and "BuildingDestroyCommand" in l and "applied" in l]
print("host:", applied[:1] or "command not applied")
time.sleep(6)
ha2, hb2 = houses(a), houses(b)
print(f"after: houses host {len(ha2)} guest {len(hb2)}")
ok = bool(applied) and "(missing 0)" in applied[0] and "selection 1" in applied[0] and len(ha2) == len(ha) - 1 and len(hb2) == len(hb) - 1
errs = [l.strip()[:160] for p in (HOSTLOG, guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
print("errors:", len(errs), errs[:2])
print("PASS" if ok and not errs else "FAIL")
