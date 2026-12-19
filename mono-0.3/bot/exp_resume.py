"""Experiment: host and guest in a co-op game; the host saves, plays on, then loads that save. What does the guest do?"""
import time
from common import boot, until
from drv import wait_port
from sync_check import check

a = boot(47811, "test 1")
b = wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest joined", every=3)
time.sleep(8)
print("joined:", check(a, b, "joined", exact=False)[1].split("|")[0])
print("host save:", a.cmd("save coop resume test"))
a.cmd("timecmd 4"); time.sleep(20); a.cmd("timecmd 3")
print("host load:", a.cmd("load coop resume test"))
t0 = time.time()
for _ in range(60):
    if a.cmd("continue").get("ok"):
        break
    time.sleep(2)
until(a, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 120, "host back in game")
print(f"host back after {time.time() - t0:.0f} s")
for k in range(6):
    time.sleep(10)
    sb = b.cmd("status")
    ok, line, _ = check(a, b, f"after load +{(k + 1) * 10}s", exact=False)
    print(sb.get("scene"), sb.get("timeScale"), line.split("\n")[0])
