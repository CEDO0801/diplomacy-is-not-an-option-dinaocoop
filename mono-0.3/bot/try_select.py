"""Debug: box-select visible units on one copy and report. Usage: try_select.py <port>"""
import sys
import time

from drv import Driver
from common import parse_units

W, H = 1280, 720
d = Driver(int(sys.argv[1]))
vis = [u for u in parse_units(d.cmd("units 1000")) if 40 < u[4] < W - 40 and 100 < u[5] < H - 100]
print("visible:", [(round(u[4]), round(u[5])) for u in vis])
if vis:
    xs, ys = [u[4] for u in vis], [u[5] for u in vis]
    box = (max(5, min(xs) - 25), max(5, min(ys) - 25), min(W - 5, max(xs) + 25), min(H - 5, max(ys) + 25))
    print("box:", [round(v) for v in box])
    d.drag(0, *box)
    for wait in (0.2, 0.5, 1.0):
        time.sleep(wait)
        print(f"after {wait}s selected:", d.cmd("status").get("selected"), d.cmd("status").get("input"))
    d.cmd("virtual off")
