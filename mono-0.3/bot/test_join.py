"""Join test: host loads "test 1" and plays 20 s; the guest stays in the main menu and must be brought into the
host's game by the mod (save transfer). Then units (counts) and economy must match. Short output."""
import sys
import time

from common import boot, until
from drv import wait_port

SAVE = sys.argv[1] if len(sys.argv) > 1 else "test 1"
from start_pair import ps
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)  # fresh copies: it used to run in the last test's game
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = boot(47811, SAVE)
a.cmd("timecmd 4")
time.sleep(20)
a.cmd("timecmd 3")
b = wait_port(47812)
t0 = time.time()
s = until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 240, "guest in the host's game", every=3)
print(f"guest joined after {time.time() - t0:.0f} s")
time.sleep(8)
a.cmd("timecmd 2")
time.sleep(2.5)
ca, cb = a.cmd("census"), b.cmd("census")
print("host  units", ca["counts"])
print("guest units", cb["counts"])
ea, eb = a.cmd("economy")["economy"], b.cmd("economy")["economy"]
print("economy equal:", ea == eb, "" if ea == eb else f"\n host {ea}\n guest {eb}")
a.cmd("timecmd 3")
ok = ca["counts"] == cb["counts"] and ea == eb
# the guest builds a house; host and guest must both get it
def count(d): return d.cmd("find BuildingBase 3000")["count"]
before = (count(a), count(b))
for sx, sy in [(620, 350), (680, 350), (620, 300), (560, 350), (700, 420), (540, 420)]:
    b.cmd("cmd ConstructionSelectCommand param 91"); time.sleep(0.6)
    b.cmd(f"mouse {sx} {sy}"); time.sleep(0.4)
    b.click(0, sx, sy); time.sleep(1.5)
    b.click(1, sx, sy); time.sleep(1.5)
    if count(a) > before[0]:
        break
b.cmd("virtual off"); time.sleep(2)
after = (count(a), count(b))
print("build: BuildingBase host/guest", before, "->", after)
ok = ok and after[0] == before[0] + 1 and after[1] == before[1] + 1
print("PASS" if ok else "FAIL")
