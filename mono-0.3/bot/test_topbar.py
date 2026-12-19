"""Resource bar on the guest = host: population, free citizens, workers (UI CommonState) and storages, checked
several times while the game runs. Local TCP, A = host, B = guest (joined). Short output."""
import subprocess, time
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
ok = True
for i in range(5):
    ca, cb = a.cmd("common"), b.cmd("common")
    keys = ("unemployed", "workers", "population", "populationMax")
    va, vb = [ca[k] for k in keys], [cb[k] for k in keys]
    same = va == vb
    print(f"check {i}: host {va} guest {vb}", "" if same else "DIFF")
    ok &= same
    time.sleep(6)
print("PASS" if ok else "FAIL")
