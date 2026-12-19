"""Right drag moves the camera (nothing selected, not building); compared with the game's middle drag. Guest."""
import time
from start_pair import start
a, b = start()
def cam(): c = b.cmd("toscreen 0 0 0"); return round(c["x"]), round(c["y"])
def go(btn, n):
    c0 = cam(); b.drag(btn, 640, 360, 400, 250, steps=20); time.sleep(0.8); c1 = cam()
    print(n, c0, "->", c1); return c0 != c1
def smooth(btn):
    """steady drag: the ground point must follow the mouse 1:1"""
    b.cmd("mouse 640 360"); time.sleep(.3); b.cmd(f"down {btn}"); out = []
    for i in range(1, 31):
        b.cmd(f"mouse {640 - 8 * i} {360 - 3 * i}"); time.sleep(0.05); c = b.cmd("toscreen 0 0 0"); out.append((c["x"], c["y"]))
    b.cmd(f"up {btn}"); time.sleep(.4)
    dx = [out[i + 1][0] - out[i][0] for i in range(3, len(out) - 1)]
    return round(min(dx), 1), round(max(dx), 1), round(sum(dx) / len(dx), 2)
c0 = cam(); r = smooth(1); c1 = cam(); print("right drag: screen x step per 8 px mouse step min/max/mean", r, c0, c1)
m = smooth(2); print("game's middle drag", m)
print("PASS" if c0 != c1 and r[0] < -2 else "FAIL")
