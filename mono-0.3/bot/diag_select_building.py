"""Click a building with the virtual mouse on host and guest and report whether it got selected."""
import re, sys, time
from drv import wait_port
a, b = wait_port(47811, 10), wait_port(47812, 10)
comp = sys.argv[1] if len(sys.argv) > 1 else "TownHall"
for d, n in ((a, "host"), (b, "guest")):
    e = d.cmd(f"find {comp} 1")["ids"].split()[0]
    v = d.cmd(f"get {e} Translation")["value"]
    x, y, z = [float(t) for t in re.findall(r"-?\d+(?:\.\d+)?(?:E-?\d+)?", v)[:3]]
    s = d.cmd(f"toscreen {x} {y + 1} {z}")
    d.click(0, int(s["x"]), int(s["y"])); time.sleep(1.0)
    print(n, comp, e, "screen", int(s["x"]), int(s["y"]), "selected:", d.cmd("selids")["ids"] or "-")
    d.cmd("virtual off")
