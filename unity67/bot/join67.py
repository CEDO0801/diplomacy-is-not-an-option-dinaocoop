"""0.4.0 join test with two copies: host A loads a save and presses continue, guest B (-coop guest) waits in the main
menu and must be brought into the host's game by the mod (save transfer). Probe67 only has boot commands, so this
checks: guest reaches GameWorld with a running clock, both stay up, frame times. Unit/economy compare comes later."""
import sys
import time

from drv import wait_port

SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"
WATCH = int(sys.argv[2]) if len(sys.argv) > 2 else 90


def call(d, c):
    """A copy that crashed closes its probe socket: report it as dead instead of ending the test."""
    try:
        return d.cmd(c)
    except (OSError, ValueError) as e:
        return {"ok": False, "dead": True, "error": f"{type(e).__name__}: {e}"}


def st(d):
    s = call(d, "status")
    if s.get("dead"):
        return {"dead": True}
    return {k: s.get(k) for k in ("scene", "timeScale", "fps", "loading", "coopWorld")}


t0 = time.time()
a = wait_port(47811, 300)
b = wait_port(47812, 300)
print(f"drivers up after {time.time() - t0:.0f} s  A {st(a)}  B {st(b)}")
end = time.time() + 180
while time.time() < end and not a.cmd("saves").get("ok"):
    time.sleep(2)
a.cmd(f"log join67 load {SAVE}")
print("A load:", a.cmd(f"load {SAVE}"))
end = time.time() + 240
while time.time() < end:
    r = a.cmd("continue")
    if r.get("ok"):
        print(f"A continue ok after {time.time() - t0:.0f} s")
        break
    time.sleep(2)
else:
    print("A NO CONTINUE:", r, st(a)); sys.exit(2)
t1 = time.time()
joined = False
last = None
while time.time() < t1 + 300:
    sb = st(b)
    if sb != last:
        print(f"  B t+{time.time() - t1:4.0f}s {sb}")
        last = sb
    if sb.get("dead"):
        print("B stopped answering"); break
    if sb["scene"] == "GameWorld" and not sb["loading"] and (sb["timeScale"] or 0) > 0:
        joined = True
        break
    if sb["loading"]:
        b.cmd("continue")  # the guest's own loading screen may wait for a click like the host's
    time.sleep(3)
print(f"guest joined: {joined} after {time.time() - t1:.0f} s")
call(a, "frames"); call(b, "frames")
alive = True
for i in range(WATCH // 10):
    time.sleep(10)
    sa, sb = st(a), st(b)
    print(f"t+{(i + 1) * 10:3d}s A {sa}  B {sb}")
    if sa.get("dead") or sb.get("dead"):
        alive = False
        print("a copy stopped answering:", "A" if sa.get("dead") else "", "B" if sb.get("dead") else "")
        break
    if sb.get("scene") != "GameWorld":
        alive = False
        print("guest left GameWorld")
        break
print("A frames:", call(a, "frames"))
print("B frames:", call(b, "frames"))
print("PASS" if joined and alive else "FAIL")
