"""Guest building panel after a REAL click (virtual mouse): click a building in the free middle of the screen on the
guest; the UI selection summary must count it and the panel must show (screenshot). Then the same for the host.
Local TCP, A = host, B = guest (joined). Short output."""
import re, subprocess, time
from common import boot, until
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
# a building in the lit middle of the screen: the guest builds a house there, the host finishes it
def ids(d): return set(d.cmd("find BuildingBase 3000")["ids"].split())
before = ids(a)
for sx, sy in [(620, 350), (680, 350), (620, 300), (560, 350), (700, 420), (540, 420)]:
    b.cmd("cmd ConstructionSelectCommand param 91"); time.sleep(0.6)
    b.cmd(f"mouse {sx} {sy}"); time.sleep(0.4)
    b.click(0, sx, sy); time.sleep(1.5); b.click(1, sx, sy); time.sleep(1.5)
    if ids(a) - before: break
b.cmd("virtual off")
new = list(ids(a) - before)[0]
a.cmd("timecmd 5")
for _ in range(90):
    time.sleep(2)
    if "InConstruction" not in a.cmd(f"comps {new}")["comps"]: break
a.cmd("timecmd 3"); time.sleep(3)
ok = True
for d, n in ((b, "guest"), (a, "host")):
    target = None
    for e in d.cmd("find BuildingBase 400")["ids"].split():
        v = d.cmd(f"get {e} Translation").get("value", "").replace("float3", "")
        nums = [float(t) for t in re.findall(r"-?\d+(?:\.\d+)?(?:E-?\d+)?", v)[:3]]
        if len(nums) < 3: continue
        s = d.cmd(f"toscreen {nums[0]} {nums[1] + 0.5} {nums[2]}")
        if 430 < s["x"] < 900 and 200 < s["y"] < 560 and s["z"] > 0:
            dist = (s["x"] - 640) ** 2 + (s["y"] - 360) ** 2  # nearest to the centre: lit, not under the fog
            if target is None or dist < target[3]: target = (e, int(s["x"]), int(s["y"]), dist)
    if not target: print(n, "no building in the free screen area"); ok = False; continue
    d.click(0, target[1], target[2]); time.sleep(2)
    st = d.cmd("selstate")["state"]
    d.cmd(f"shot D:/coop-test/dinao/logs/panel_{n}.png"); d.cmd("virtual off")
    print(n, target, "| selected:", d.cmd("selids")["ids"], "|", st[:120])
    ok &= "buildingsSelectedCount=1" in st
print("PASS" if ok else "FAIL")
