"""Step 2 test, host busy: host selects its own units (left group), guest selects others (right group) and moves them.
Host's units must stay, guest's units must move on the host, host's selection must be the same afterwards.
Expects both copies already running in the same loaded save (run after test_forward.py)."""
import math
import sys
import time

from drv import Driver
from common import parse_units

W, H = 1280, 720
a, b = Driver(47811), Driver(47812)


def positions(d, ids):
    out = {}
    for part in d.cmd("pos " + " ".join(ids)).get("pos", "").split():
        k, v = part.split("=")
        out[k] = None if v == "gone" else tuple(float(x) for x in v.split(","))
    return out


def box(d, pts):
    xs = [p[0] for p in pts]
    ys = [p[1] for p in pts]
    d.drag(0, max(5, min(xs) - 25), max(5, min(ys) - 25), min(W - 5, max(xs) + 25), min(H - 5, max(ys) + 25))
    time.sleep(0.4)
    ids = d.cmd("selids").get("ids", "").split()
    d.cmd("virtual off")
    return ids


# both sims ran apart since the last test, so pick units by their positions in each copy's own screen
ua = [u for u in parse_units(a.cmd("units 500")) if 40 < u[4] < W - 40 and 100 < u[5] < H - 100]
ub = [u for u in parse_units(b.cmd("units 500")) if 40 < u[4] < W - 40 and 100 < u[5] < H - 100]
if len(ua) < 4 or len(ub) < 4:
    raise SystemExit(f"FAIL: too few visible units (host {len(ua)}, guest {len(ub)})")
ua.sort(key=lambda u: u[4])
ub.sort(key=lambda u: u[4])
# 0.3.8: disjoint thirds. Units both select are handed over now (#21), so overlapping boxes would shrink the host selection
host_ids = box(a, [(u[4], u[5]) for u in ua[: max(2, len(ua) // 3)]])
guest_ids = box(b, [(u[4], u[5]) for u in ub[-max(2, len(ub) // 3):]])
guest_ids = [i for i in guest_ids if i not in host_ids]
print(f"host selected {len(host_ids)}, guest selected {len(guest_ids)} (overlap removed)")
if not host_ids or not guest_ids:
    raise SystemExit("FAIL: empty selection")

# guest ids are guest entities (the keyframe maps them, ids differ from the host's): measure them on the guest,
# whose puppets show the host's positions
pa_host, pa_guest = positions(a, host_ids), positions(b, guest_ids)
cx = sum(u[4] for u in ub) / len(ub)
b.click(1, 120 if cx > W / 2 else W - 120, H / 2)
ground = b.cmd("status").get("input", "")
gx, gz = (float(v.rstrip("f")) for v in ground.split("ground=float2(")[1].split(")")[0].split(", "))
b.cmd("virtual off")
print(f"guest move target {gx:.1f},{gz:.1f}")
time.sleep(6)
qa_host, qa_guest = positions(a, host_ids), positions(b, guest_ids)
host_sel_after = a.cmd("selids").get("ids", "").split()


def d(p):
    return math.hypot(p[0] - gx, p[1] - gz)


guest_moved = sum(1 for i in guest_ids if pa_guest.get(i) and qa_guest.get(i) and d(qa_guest[i]) < d(pa_guest[i]) - 3)
host_moved_to_target = sum(1 for i in host_ids if pa_host.get(i) and qa_host.get(i) and d(qa_host[i]) < d(pa_host[i]) - 3)
print(f"guest units (seen on guest) closer to target {guest_moved}/{len(guest_ids)}, host units closer {host_moved_to_target}/{len(host_ids)}")
print(f"host selection kept: {sorted(host_sel_after) == sorted(host_ids)} ({len(host_sel_after)} now)")
ok = guest_moved >= max(1, len(guest_ids) // 2) and host_moved_to_target == 0 and sorted(host_sel_after) == sorted(host_ids)
print("PASS" if ok else "FAIL")
sys.exit(0 if ok else 1)
