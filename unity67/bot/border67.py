"""0.4.1 point 2, guest camera in the map corner. Cause seen in rejoin run rj2 (join 16): the guest window had no
focus while the player waited for the join, the game still read the cursor at the top-right screen border and its
border scroll flew the camera to (500,500). Fix: Inp.cs UnfocusedBorderPatch (no border scroll without focus).
This bot puts the game's cursor at the top-right border (TestApi "fakemouse", the position the game's input reads)
on an unfocused copy and checks that the camera stays. Mutation: with the guard switched off ("feature focusscroll
off") the same cursor must move the camera far, so the check can fail. Host and guest.
Usage: border67.py <save> [ignored]"""
import math
import sys
import time

from pair67 import call, st as state, start

SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"
res = []


def r(name, ok, info=""):
    res.append(ok)
    print(f"[{name}] {'PASS' if ok is True else 'FAIL' if ok is False else 'INFO'} {info}", flush=True)


def cam(d):
    v = call(d, "vin")
    return (v.get("cx"), v.get("cz")) if v.get("ok") else None


def dist(p, q):
    return math.hypot(p[0] - q[0], p[1] - q[1]) if p and q else -1


def done():
    n_pass = sum(1 for x in res if x is True)
    n_fail = sum(1 for x in res if x is False)
    print(f"==== {n_pass} pass / {n_fail} fail", flush=True)
    sys.exit(1 if n_fail else 0)


a, b, joined = start(SAVE)
r("join", joined)
if not joined:
    done()
time.sleep(5)
call(a, "timecmd 3")

for name, d in (("guest", b), ("host", a)):
    fm = call(d, "fakemouse")
    print(name, "state:", fm)
    if fm.get("focused"):
        r(f"{name}: window unfocused (needed for this check)", None, "window has focus, check skipped")
        continue
    w, h = fm.get("screenW", 0), fm.get("screenH", 0)
    c0 = cam(d)
    b0 = call(d, "fakemouse").get("blocked", 0)
    call(d, f"fakemouse {w - 2} {h - 2}")
    time.sleep(6)
    c1 = cam(d)
    b1 = call(d, "fakemouse").get("blocked", 0)
    print(f"{name} camera {c0} -> {c1}, guard blocked frames {b0} -> {b1}")
    r(f"{name}: cursor at the top-right border without focus, camera stays", 0 <= dist(c0, c1) < 20, f"{c0} -> {c1}")
    r(f"{name}: the guard did the blocking", b1 > b0, f"blocked {b0} -> {b1}")
    # mutation: guard off, the game's border scroll moves the camera (so the check above can fail)
    print(name, "guard off:", call(d, "feature focusscroll off"))
    time.sleep(4)
    c2 = cam(d)
    print(f"{name} camera with the guard off: {c1} -> {c2}")
    r(f"{name}: mutation, guard off -> the camera scrolls away", dist(c1, c2) > 50, f"{c1} -> {c2}")
    print(name, "guard on:", call(d, "feature focusscroll on"), call(d, "fakemouse off"))
    # back near the start for the next side
    time.sleep(2)
    if c0:
        call(d, f"camjump {c0[0]} {c0[1]}")
    time.sleep(2)

print("alive:", state(a), state(b))
done()
