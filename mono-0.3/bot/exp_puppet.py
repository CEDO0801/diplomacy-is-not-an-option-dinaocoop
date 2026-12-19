"""Experiment for step 3b (single copy A, no co-op): what keeps moving and animating when simulation systems are off?
1. load, move a group, record position + animation of 3 units twice (baseline)
2. switch off movement/AI groups, record again: do positions stop? does animation time still advance?
3. teleport is not possible from here; just observe. In-game screenshots go to D:/coop-test/dinao/logs/shots."""
import sys
import time

from common import boot, parse_units

SHOTS = "D:/coop-test/dinao/logs/shots"
W, H = 1280, 720
d = boot(47811, sys.argv[1] if len(sys.argv) > 1 else "test 1")
time.sleep(2)

vis = sorted([u for u in parse_units(d.cmd("units 1000")) if 40 < u[4] < W - 40 and 100 < u[5] < H - 100], key=lambda u: u[4])
xs, ys = [u[4] for u in vis], [u[5] for u in vis]
d.drag(0, max(5, min(xs) - 25), max(5, min(ys) - 25), min(W - 5, max(xs) + 25), min(H - 5, max(ys) + 25))
time.sleep(0.7)
ids = d.cmd("selids").get("ids", "").split()[:3]
d.click(1, W - 150, H / 2)
d.cmd("virtual off")
print("watching", ids)


def snap(label):
    for i in ids:
        pos = d.cmd(f"pos {i}").get("pos")
        an = [d.cmd(f"get {i} {n}").get("value", "?") for n in ("MmAnimationPropertyType", "MmAnimationPropertyTime", "MmAnimationPropertyLoop")]
        print(f"  {label} {pos} anim type[{an[0]}] time[{an[1]}] loop[{an[2]}]")


time.sleep(1)
snap("moving t0")
d.cmd(f"shot {SHOTS}/1-moving.png")
time.sleep(1)
snap("moving t1")

groups = "PathFindingGroup FightGroup ResourceDeliveryGroup ResourceProducingGroup PhysicsSystemsGroup LoiteringSystem"
print("sys off:", d.cmd(f"sys off {groups}"))
time.sleep(1)
snap("off t0")
time.sleep(1)
snap("off t1")
d.cmd(f"shot {SHOTS}/2-sim-off.png")
time.sleep(1)
print("sys on:", d.cmd(f"sys on {groups}"))
time.sleep(1)
snap("on again")
print("status:", d.cmd("status"))
