"""Step 3b test: guest in puppet mode must show the host's units. Compares unit sets by nearest neighbour.
A = host (-coop host), B = guest (-coop guest), both on the main menu. Writes in-game screenshots."""
import math
import statistics
import sys
import threading
import time

from common import boot, parse_units

SAVE = sys.argv[1] if len(sys.argv) > 1 else "test 1"
MINUTES = float(sys.argv[2]) if len(sys.argv) > 2 else 3
SHOTS = "D:/coop-test/dinao/logs/shots"
W, H = 1280, 720
drivers = {}


def start(name, port):
    drivers[name] = boot(port, SAVE)


ts = [threading.Thread(target=start, args=x) for x in (("A", 47811), ("B", 47812))]
for t in ts:
    t.start()
for t in ts:
    t.join()
a, b = drivers["A"], drivers["B"]
print("both running")
time.sleep(3)


def visible(d):
    return sorted([u for u in parse_units(d.cmd("units 1000")) if 40 < u[4] < W - 40 and 100 < u[5] < H - 100], key=lambda u: u[4])


def box_move(d, units, target):
    xs, ys = [u[4] for u in units], [u[5] for u in units]
    d.drag(0, max(5, min(xs) - 25), max(5, min(ys) - 25), min(W - 5, max(xs) + 25), min(H - 5, max(ys) + 25))
    time.sleep(0.7)
    n = len(d.cmd("selids").get("ids", "").split())
    d.click(1, *target)
    time.sleep(0.3)
    d.cmd("virtual off")
    return n


def compare():
    ua = [(u[2], u[3]) for u in parse_units(a.cmd("units 100000"))]
    ub = [(u[2], u[3]) for u in parse_units(b.cmd("units 100000"))]
    d = [min(math.hypot(x - p, z - q) for p, q in ub) for x, z in ua] if ub else []
    return len(ua), len(ub), d


vb = visible(b)
if not vb:
    raise SystemExit("FAIL: no units visible on the guest")
sel_before = {(u[0], u[1]): (u[2], u[3]) for u in parse_units(a.cmd("units 100000"))}
n = box_move(b, vb, (W - 150, H / 2))  # only soldiers are selectable
print(f"guest selected {n} and right-clicked")
time.sleep(6)
moved_host = sum(1 for u in parse_units(a.cmd("units 100000"))
                 if (u[0], u[1]) in sel_before and math.hypot(u[2] - sel_before[(u[0], u[1])][0], u[3] - sel_before[(u[0], u[1])][1]) > 5)
print(f"host: {moved_host} units moved >5 m after the guest's order (expected >= {n})")

t0 = time.time()
shot = 0
while True:
    na, nb, d = compare()
    if d:
        print(f"t+{time.time() - t0:5.0f}s units host {na} guest {nb} | nearest diff mean {statistics.mean(d):5.2f} "
              f"median {statistics.median(d):5.2f} max {max(d):6.2f} | >1m {sum(1 for x in d if x > 1)} >3m {sum(1 for x in d if x > 3)}")
    if shot < 2:
        a.cmd(f"shot {SHOTS}/puppet-host-{shot}.png")
        b.cmd(f"shot {SHOTS}/puppet-guest-{shot}.png")
        shot += 1
    if time.time() - t0 >= MINUTES * 60:
        break
    time.sleep(15)
