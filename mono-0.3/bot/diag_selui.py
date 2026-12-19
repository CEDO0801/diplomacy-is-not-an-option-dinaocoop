"""Guest building panel: select the same building on host and guest (driver tag = like a click), compare the UI
selection summary. Copies must be running in a co-op game."""
import sys, time
from drv import wait_port
a, b = wait_port(47811, 10), wait_port(47812, 10)
comp = sys.argv[1] if len(sys.argv) > 1 else "Barraks"
for d, n in ((a, "host"), (b, "guest")):
    e = d.cmd(f"find {comp} 1")["ids"].split()[0]
    d.cmd(f"tag {e} + Selected"); time.sleep(1.5)
    print(n, comp, e, "|", d.cmd("selstate")["state"][:300])
    d.cmd(f"tag {e} - Selected")
