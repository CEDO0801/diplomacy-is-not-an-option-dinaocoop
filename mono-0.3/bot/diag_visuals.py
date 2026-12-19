"""Exploration: what the host draws and the guest does not, around a guest-placed house (blueprint, building,
finished, demolished) and at a guest move target. Local TCP, A = host, B = guest."""
import subprocess, sys, time
from common import boot, until, visual_diff
from drv import wait_port

def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()

ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = boot(47811, sys.argv[1] if len(sys.argv) > 1 else "test 1")
b = wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in game", every=3)
time.sleep(8)
def ids(d): return set(d.cmd("find BuildingBase 3000")["ids"].split())
def pos(d, e):
    v = d.cmd(f"get {e} Translation").get("value", "")
    nums = [float(t) for t in v.replace("float3(", "").replace("f", "").replace(")", "").replace("Value=", "").replace(";", "").split(",")]
    return nums[0], nums[2]
ba = ids(a)
for sx, sy in [(620, 350), (680, 350), (620, 300), (560, 350), (700, 420), (540, 420)]:
    b.cmd("cmd ConstructionSelectCommand param 91"); time.sleep(0.6)
    b.cmd(f"mouse {sx} {sy}"); time.sleep(0.4)
    b.click(0, sx, sy); time.sleep(1.5)
    b.click(1, sx, sy); time.sleep(1.5)
    if ids(a) - ba: break
b.cmd("virtual off")
na = list(ids(a) - ba)
if not na: raise SystemExit("FAIL: not placed")
x, z = pos(a, na[0]); print("house at", round(x, 1), round(z, 1))
time.sleep(1.5)
d, ia, ib = visual_diff(a, b, x, z, 6, "blueprint")


a.cmd("timecmd 5")
time.sleep(12)
d, ia, ib = visual_diff(a, b, x, z, 6, "building")


a.cmd("timecmd 3")
time.sleep(25)
d, ia, ib = visual_diff(a, b, x, z, 6, "finished")
gid = [i for i in b.cmd("find BuildingBase 3000")["ids"].split() if abs(pos(b, i)[0]-x) < .5 and abs(pos(b, i)[1]-z) < .5]
print("guest house", gid)
b.cmd(f"tag {gid[0]} + Selected"); time.sleep(0.4); b.cmd("cmd BuildingDestroyCommand late")
for t in (0.5, 1.0, 2.0, 4.0):
    time.sleep(t if t == 0.5 else 0.5 * t)
    d, ia, ib = visual_diff(a, b, x, z, 8, f"demolish +{t}s")
    print("  H", [i.split('|')[0] + '@' + i.split('|')[2] for i in ia][:12])
    print("  G", [i.split('|')[0] + '@' + i.split('|')[2] for i in ib][:12])
