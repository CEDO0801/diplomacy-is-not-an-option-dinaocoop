"""Training state: select the barracks on host and guest, show the UI training state the train command reads;
then the guest trains one unit and the host's InTraining count must go up."""
import subprocess, sys, time
from common import boot, until
from drv import wait_port
def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = boot(47811, "test 1 selbst"); b = wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in game", every=3)
time.sleep(8)
ba, bb = a.cmd("find Barraks 1")["ids"], b.cmd("find Barraks 1")["ids"]
print("barracks", ba, bb)
fs = a.cmd("find FoodStorage 1")["ids"]
print("food storage", a.cmd(f"get {fs} FoodStorage")["value"][:120])
for f in ("stored", "value"):
    if a.cmd(f"set {fs} FoodStorage {f} 50").get("ok"): break
time.sleep(1); print("food now", a.cmd(f"get {fs} FoodStorage")["value"][:80])
b.cmd(f"tag {bb} + Selected"); time.sleep(1.5)
print("guest", b.cmd("trainstate")["state"]); print("host ", a.cmd("trainstate")["state"])
print("InTraining host/guest before", a.cmd("find InTraining 50")["count"], b.cmd("find InTraining 50")["count"])
print("queue host/guest", a.cmd(f"queue {ba}"), b.cmd(f"queue {bb}"))
b.cmd("cmd UnitTrainCommand param 66 late"); time.sleep(3)
print("after GUEST train: host", a.cmd(f"queue {ba}").get("queue"), "| guest", b.cmd(f"queue {bb}").get("queue"))
b.cmd(f"tag {bb} - Selected")
a.cmd(f"tag {ba} + Selected"); time.sleep(1.5)
print("host trainstate", a.cmd("trainstate")["state"])
a.cmd("cmd UnitTrainCommand param 66 late"); time.sleep(3)
print("after HOST train: host", a.cmd(f"queue {ba}").get("queue"), "| guest", b.cmd(f"queue {bb}").get("queue"))
