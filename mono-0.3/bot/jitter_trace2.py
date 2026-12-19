"""Guest only: one unit per frame in a 2000-unit fight at fast speed (session time, frame ms, x, z)."""
import time
from start_pair import start
a, b = start("test 1")
time.sleep(3); a.cmd("timecmd 3"); time.sleep(2)
src = next(it.split()[5] for it in a.cmd("census")["list"].split(";") if it.startswith("enemy ") and it.split()[4] == "1")
a.cmd(f"clonemany {src} 2000 1.5"); time.sleep(4); a.cmd("timecmd 4"); time.sleep(4)
b.cmd("jitter trace 40"); a.cmd("jitter trace 40"); time.sleep(2)
for n, d in (("GUEST", b), ("HOST", a)):
    print(n)
    prev = None
    for row in d.cmd("jitter tracedump")["result"].split(";"):
        if not row: continue
        st, ms, x, z = map(float, row.split())
        if prev: print(f"   st {st:.4f} dst {1000*(st-prev[0]):6.1f}ms frame {ms:5.1f}  step {1000*((x-prev[1])**2+(z-prev[2])**2)**.5:6.1f}mm")
        prev = (st, x, z)
