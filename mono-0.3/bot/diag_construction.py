"""Guest places a house; compare the new building's components on host and guest while it is under construction."""
import time
from drv import wait_port
a, b = wait_port(47811, 10), wait_port(47812, 10)
def ids(d): return set(d.cmd("find BuildingBase 3000")["ids"].split())
ba, bb = ids(a), ids(b)
for sx, sy in [(620, 350), (680, 350), (620, 300), (560, 350), (700, 420), (540, 420)]:
    b.cmd("cmd ConstructionSelectCommand param 91"); time.sleep(0.6)
    b.cmd(f"mouse {sx} {sy}"); time.sleep(0.4)
    b.click(0, sx, sy); time.sleep(1.5)
    b.click(1, sx, sy); time.sleep(1.5)
    if ids(a) - ba: break
b.cmd("virtual off"); time.sleep(2)
na, nb = list(ids(a) - ba), list(ids(b) - bb)
print("new host", na, "guest", nb)
if na and nb:
    ca = set(x.split("=")[0].split(".")[-1] for x in a.cmd(f"comps {na[0]}")["comps"].split())
    cb = set(x.split("=")[0].split(".")[-1] for x in b.cmd(f"comps {nb[0]}")["comps"].split())
    print("host only:", sorted(ca - cb)); print("guest only:", sorted(cb - ca))
