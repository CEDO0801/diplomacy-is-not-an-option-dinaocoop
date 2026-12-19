"""Market deal by the GUEST: the host must trade the guest's panel values (not its own), and the guest's zeppelin
must fly too (market commands run on both). Save with a market: "test 1 selbst" (made by the owner in copy A).
Local TCP, A = host, B = guest. Short output."""
import re, subprocess, sys, time
from common import boot, until, guest_log
from drv import wait_port

SAVE = sys.argv[1] if len(sys.argv) > 1 else "test 1 selbst"
HOSTLOG = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"
def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = boot(47811, SAVE)
b = wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in game", every=3)
time.sleep(8)
def res(d):
    e = d.cmd("economy")["economy"]
    return {k: int(v) for k, v in re.findall(r"(Wood|Stone|Food|Iron|Money)Storage=(-?\d+)", e)}
def flying(d): return d.cmd("find AirshipFlight 3")["count"]
print("markets host/guest", a.cmd("find Market 3")["count"], b.cmd("find Market 3")["count"], "| airships", a.cmd("find Airship 3")["count"], b.cmd("find Airship 3")["count"])
a.cmd("deal 0 0 0 0")  # the host's own panel holds something else
ra, rb = res(a), res(b)
print("before host", ra, "guest", rb)
print("guest deal:", b.cmd("deal 2 20 1 5")["deal"])
b.cmd("cmd MarketDealCommand late"); time.sleep(3)
applied = [l.strip()[19:200] for l in open(HOSTLOG, encoding="utf-8", errors="replace") if "MarketDealCommand" in l and "applied" in l]
print("host:", applied[-1:] or "not applied")
fa, fb = flying(a), flying(b)
time.sleep(3)
ra2, rb2 = res(a), res(b)
print("after  host", ra2, "guest", rb2, "| zeppelin flying host", fa, "guest", fb)
ok = bool(applied) and ra2.get("Stone", 0) == ra.get("Stone", 0) - 20 and fa == 1 and fb == 1 and ra2 == rb2
# zeppelin back (fast forward), then a deal by the HOST must fly on the guest too
a.cmd("timecmd 5")
for _ in range(60):
    time.sleep(2)
    if flying(a) == 0 and a.cmd("find AirshipUnloading 3")["count"] == 0: break
a.cmd("timecmd 3"); time.sleep(4)
ra3, rb3 = res(a), res(b)
print("returned host", ra3, "guest", rb3, "| flying", flying(a), flying(b))
ok = ok and ra3 == rb3 and flying(b) == 0
a.cmd("deal 2 20 1 5"); a.cmd("cmd MarketDealCommand late"); time.sleep(3)
print("host deal: flying host", flying(a), "guest", flying(b), "| stone", res(a).get("Stone"), res(b).get("Stone"))
ok = ok and flying(a) == 1 and flying(b) == 1
errs = [l.strip()[:160] for p in (HOSTLOG, guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
print("errors:", len(errs), errs[:2]); print("PASS" if ok and not errs else "FAIL")
