"""Step 3a measurement: both sims get the same commands. How far apart do they drift?
A = host (-coop host), B = guest (-coop guest), both on the main menu."""
import math
import statistics
import sys
import threading
import time

from common import boot, parse_units

SAVE = sys.argv[1] if len(sys.argv) > 1 else "test 1"
MINUTES = float(sys.argv[2]) if len(sys.argv) > 2 else 3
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
time.sleep(2)


def visible(d):
    return sorted([u for u in parse_units(d.cmd("units 1000")) if 40 < u[4] < W - 40 and 100 < u[5] < H - 100], key=lambda u: u[4])


def box_move(d, units, target):
    xs, ys = [u[4] for u in units], [u[5] for u in units]
    d.drag(0, max(5, min(xs) - 25), max(5, min(ys) - 25), min(W - 5, max(xs) + 25), min(H - 5, max(ys) + 25))
    time.sleep(0.4)
    n = len(d.cmd("selids").get("ids", "").split())
    d.click(1, *target)
    time.sleep(0.3)
    d.cmd("virtual off")
    return n


va, vb = visible(a), visible(b)
n_guest = box_move(b, vb[len(vb) // 2:], (120, H / 2))
time.sleep(1.5)
n_host = box_move(a, va[: len(va) // 2], (W - 120, H / 2))
print(f"guest moved {n_guest} units left, host moved {n_host} units right")


def sample():
    ua = {(u[0], u[1]): (u[2], u[3]) for u in parse_units(a.cmd("units 100000"))}
    ub = {(u[0], u[1]): (u[2], u[3]) for u in parse_units(b.cmd("units 100000"))}
    common = set(ua) & set(ub)
    d = [math.hypot(ua[k][0] - ub[k][0], ua[k][1] - ub[k][1]) for k in common]
    return len(ua), len(ub), len(common), d


end = time.time() + MINUTES * 60
t0 = time.time()
while True:
    na, nb, nc, d = sample()
    if d:
        print(f"t+{time.time() - t0:5.0f}s citizens host {na} guest {nb} same id {nc} | pos diff mean {statistics.mean(d):6.2f} "
              f"median {statistics.median(d):6.2f} max {max(d):6.2f} | >1m {sum(1 for x in d if x > 1)} >5m {sum(1 for x in d if x > 5)}")
    if time.time() >= end:
        break
    time.sleep(15)
