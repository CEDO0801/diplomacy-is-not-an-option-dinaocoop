"""Partner view: the guest holds a house preview (not placed) -> the host must see it (screenshot) and the guest's
name tag; the host starts a wall line (not finished) -> the guest sees it. Nothing may get built by this.
Local TCP, A = host, B = guest. Screenshots in logs/partner_*.png."""
import subprocess, time
from common import boot, until, guest_log
from drv import wait_port
OUT = "D:/coop-test/dinao/logs"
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
def count(d): return d.cmd("find BuildingBase 3000")["count"]
c0 = (count(a), count(b))
# guest: house preview held over a spot
b.cmd("cmd ConstructionSelectCommand param 91"); time.sleep(0.8)
for x in (600, 620, 640): b.cmd(f"mouse {x} 360"); time.sleep(0.2)
time.sleep(1.0)
a.cmd(f"shot {OUT}/partner_host_sees_house.png"); b.cmd(f"shot {OUT}/partner_guest_own_house.png")
b.click(1, 640, 360); time.sleep(0.4); b.click(1, 640, 360); b.cmd("virtual off"); time.sleep(0.5)
# host: wall line started, not finished
a.cmd("cmd ConstructionSelectCommand param 171"); time.sleep(0.8)
a.cmd("mouse 560 330"); time.sleep(0.3); a.click(0, 560, 330); time.sleep(0.6)
for x in (600, 640, 690): a.cmd(f"mouse {x} 330"); time.sleep(0.2)
time.sleep(1.0)
b.cmd(f"shot {OUT}/partner_guest_sees_wall.png")
a.click(1, 640, 360); time.sleep(0.4); a.click(1, 640, 360); a.cmd("virtual off"); time.sleep(2)
c1 = (count(a), count(b))
print("buildings before", c0, "after", c1)
errs = [l.strip()[:160] for p in (HOSTLOG, guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l or "no model" in l]
print("errors:", len(errs), errs[:3]); print("nothing built:", c0 == c1, "| check the screenshots")
