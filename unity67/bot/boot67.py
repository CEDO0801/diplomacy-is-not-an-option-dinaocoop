"""0.4.0 boot test (copy A alone): wait for the probe67 driver, load a save, press continue, watch the game run.
Usage: python -u boot67.py [save name] [watch seconds]. Short output; the run script reads the mod log afterwards."""
import sys
import time

from drv import wait_port

SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"
WATCH = int(sys.argv[2]) if len(sys.argv) > 2 else 60


def st(d):
    s = d.cmd("status")
    return {k: s.get(k) for k in ("scene", "timeScale", "fps", "loading", "coopWorld", "frame")}


t0 = time.time()
d = wait_port(47811, 300)
print(f"driver up after {time.time() - t0:.0f} s: {st(d)}")
end = time.time() + 180
while time.time() < end:
    r = d.cmd("saves")
    if r.get("ok"):
        break
    time.sleep(2)
print("saves:", r)
print("missions:", d.cmd("missions"))
d.cmd(f"log boot67 load {SAVE}")
r = d.cmd(f"load {SAVE}")
print("load:", r)
if not r.get("ok"):
    sys.exit(1)
end = time.time() + 240
while time.time() < end:
    r = d.cmd("continue")
    if r.get("ok"):
        print(f"continue ok after {time.time() - t0:.0f} s")
        break
    time.sleep(2)
else:
    print("NO CONTINUE:", r, st(d))
    sys.exit(2)
d.cmd("frames")  # reset
for i in range(WATCH // 5):
    time.sleep(5)
    print(f"t+{(i + 1) * 5:3d}s", st(d))
print("frames:", d.cmd("frames"))
