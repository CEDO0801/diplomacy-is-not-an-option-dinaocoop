"""One unit's drawn position and session time per frame, host and guest (driver "jitter trace")."""
import time
from start_pair import start
a, b = start("test 1")
time.sleep(3); a.cmd("timecmd 3"); time.sleep(2)
src = next(it.split()[5] for it in a.cmd("census")["list"].split(";") if it.startswith("enemy ") and it.split()[4] == "1")
a.cmd(f"clonemany {src} 300 1.5"); time.sleep(5)
for name, d in (("HOST", a), ("GUEST", b)):
    d.cmd("jitter trace 40")
time.sleep(2)
for name, d in (("HOST", a), ("GUEST", b)):
    print(name, "sessiontime dt_ms x z")
    for row in d.cmd("jitter tracedump")["result"].split(";"):
        if row: print("  ", row)
