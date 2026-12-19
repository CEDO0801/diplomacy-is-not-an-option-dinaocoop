"""Rotation: the guest rotates its house preview (ConstructionRotateCommand, local like the game's key), the host's
partner view gets that rotation, and the house the host builds must have the same rotation. Local TCP."""
import re, subprocess, time
from common import boot, until, guest_log
from drv import wait_port
def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = boot(47811, "test 1"); b = wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in game", every=3)
time.sleep(8)
def rot(d, e): return [round(float(t), 3) for t in re.findall(r"-?\d+(?:\.\d+)?(?:E-?\d+)?", d.cmd(f"get {e} Rotation")["value"].replace("float4", "").replace("quaternion", ""))[:4]]
def ids(d): return set(d.cmd("find BuildingBase 3000")["ids"].split())
before = ids(a)
b.cmd("cmd ConstructionSelectCommand param 91"); time.sleep(0.8)
b.cmd("mouse 620 350"); time.sleep(0.5)
pv = b.cmd("find CurrentBuildingForConstruction 3")["ids"].split()[0]
r0 = rot(b, pv)
b.cmd("cmd ConstructionRotateCommand param 1"); time.sleep(0.8)
r1 = rot(b, pv)
print("guest preview rotation before", r0, "after rotate", r1)
time.sleep(0.6)
a.cmd("shot D:/coop-test/dinao/logs/rotate_host_sees.png")
b.click(0, 620, 350); time.sleep(3)
new = list(ids(a) - before)
b.click(1, 620, 350); time.sleep(0.4); b.click(1, 620, 350); b.cmd("virtual off")
ra = rot(a, new[0]) if new else None
print("host built", new, "rotation", ra)
ok = r0 != r1 and ra is not None and all(abs(x - y) < 0.01 for x, y in zip(ra, r1))
print("PASS" if ok else "FAIL")
