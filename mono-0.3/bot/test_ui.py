"""UI look: host A plays endless Troublesome valley at the fastest speed without defence; guest B (local TCP) joins.
In-game screenshots of both after 60 s and after the host's game ends (first wave destroys the castle, ~3-4 min).
Usage: test_ui.py [map=-9]"""
import subprocess
import sys
import time

from common import boot, until
from drv import wait_port

MAP = sys.argv[1] if len(sys.argv) > 1 else "-9"
OUT = "D:/coop-test/dinao/logs"


def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()


ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
time.sleep(4)
print(ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'"))
print(ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'"))
a = boot(47811, f"endless:{MAP}")
b = wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest joined", every=3)
print("guest joined", flush=True)
a.cmd("timecmd 5")
time.sleep(60)
for n, d in (("host", a), ("guest", b)):
    print(n, d.cmd(f"shot {OUT}/ui_{n}_1.png").get("ok"))
end = time.time() + 420
over = None
while time.time() < end:
    if a.cmd("status").get("timeScale", 1) == 0:
        over = over or time.time()
        if time.time() - over > 6:
            break
    else:
        over = None
    time.sleep(2)
print("host stopped (game over?)" if over else "host still running after 7 min")
time.sleep(3)
for n, d in (("host", a), ("guest", b)):
    print(n, d.cmd(f"shot {OUT}/ui_{n}_2.png").get("ok"), d.cmd("status").get("timeScale"))
