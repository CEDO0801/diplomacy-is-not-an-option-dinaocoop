"""Step 2 test: guest (B) box-selects units and right-click moves them; the host (A) must move them, B must not.

Expects A started with `-coop host` and B with `-coop guest`, both on the main menu."""
import math
import sys
import threading
import time

from common import boot, parse_units

SAVE = sys.argv[1] if len(sys.argv) > 1 else "test 1"
W, H = 1280, 720
HOST, GUEST = 47811, 47812

drivers = {}


def start(name, port):
    drivers[name] = boot(port, SAVE)


threads = [threading.Thread(target=start, args=a) for a in (("A", HOST), ("B", GUEST))]
for t in threads:
    t.start()
for t in threads:
    t.join()
a, b = drivers["A"], drivers["B"]
print("both running")
time.sleep(3)


def positions(d, ids):
    out = {}
    for part in d.cmd("pos " + " ".join(ids)).get("pos", "").split():
        k, v = part.split("=")
        out[k] = None if v == "gone" else tuple(float(x) for x in v.split(","))
    return out


units = parse_units(b.cmd("units 500"))
vis = [(u[4], u[5]) for u in units if 40 < u[4] < W - 40 and 120 < u[5] < H - 120]
if not vis:
    raise SystemExit("FAIL: no unit visible on the guest screen")
cx = sum(x for x, _ in vis) / len(vis)
cy = sum(y for _, y in vis) / len(vis)
host_sel_before = a.cmd("selids").get("ids", "")

b.drag(0, max(10, cx - 160), max(10, cy - 110), min(W - 10, cx + 160), min(H - 10, cy + 110))
time.sleep(0.5)
ids = b.cmd("selids").get("ids", "").split()
print(f"guest selected {len(ids)}: {ids}")
if not ids:
    raise SystemExit("FAIL: guest selected nothing")

before_a, before_b = positions(a, ids), positions(b, ids)
tx, ty = (cx + 250 if cx < W / 2 else cx - 250), cy
b.click(1, tx, ty)
time.sleep(0.3)
ground = b.cmd("status").get("input", "")
gx, gz = (float(v.rstrip("f")) for v in ground.split("ground=float2(")[1].split(")")[0].split(", "))
print(f"guest right-clicked ground {gx:.1f},{gz:.1f}")
b.cmd("virtual off")

time.sleep(6)
after_a, after_b = positions(a, ids), positions(b, ids)
host_sel_after = a.cmd("selids").get("ids", "")


def dist(p):
    return math.hypot(p[0] - gx, p[1] - gz)


moved_a = sum(1 for i in ids if before_a.get(i) and after_a.get(i) and dist(after_a[i]) < dist(before_a[i]) - 3)
moved_b = sum(1 for i in ids if before_b.get(i) and after_b.get(i) and dist(after_b[i]) < dist(before_b[i]) - 3)
print(f"host: {moved_a}/{len(ids)} closer to target by >3; guest: {moved_b}/{len(ids)}")
for i in ids:
    print(f"  {i}: A {before_a.get(i)} -> {after_a.get(i)}   B {before_b.get(i)} -> {after_b.get(i)}")
print(f"host selection before '{host_sel_before}' after '{host_sel_after}'")

ok = moved_a >= max(1, len(ids) // 2) and moved_b <= len(ids) // 4 and host_sel_before == host_sel_after
print("PASS" if ok else "FAIL")
sys.exit(0 if ok else 1)
