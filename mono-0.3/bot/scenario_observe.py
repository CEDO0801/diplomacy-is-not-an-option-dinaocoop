"""Scenario 1: load a save, box-select units, right-click move. Watches what the probe logs."""
import json
import sys
import time

from drv import wait_port

SAVE = sys.argv[1] if len(sys.argv) > 1 else "test 1"
W, H = 1280, 720


def until(d, pred, seconds, what, every=2.0):
    end = time.time() + seconds
    while time.time() < end:
        s = d.cmd("status")
        if pred(s):
            return s
        time.sleep(every)
    raise SystemExit(f"timeout waiting for {what}: {s}")


def main():
    d = wait_port()
    print("menu:", until(d, lambda s: s.get("scene") == "MainMenu", 120, "main menu")["scene"])
    for _ in range(30):
        r = d.cmd("saves")
        if r.get("ok"):
            break
        time.sleep(2)
    print("saves:", r)
    print("load:", d.cmd(f"load {SAVE}"))
    end = time.time() + 180
    while time.time() < end:
        r = d.cmd("continue")
        if r.get("ok"):
            print("continue: ok")
            break
        time.sleep(2)
    else:
        raise SystemExit("loading screen never offered continue")
    s = until(d, lambda s: s.get("timeScale", 0) > 0, 60, "game running")
    print("running:", json.dumps(s))
    time.sleep(2)

    units = d.cmd("units 200")
    vis = []
    for part in units.get("units", "").split(";"):
        part = part.strip()
        if "->" not in part:
            continue
        x, y = (float(v) for v in part.split("->")[1].split(","))
        if 40 < x < W - 40 and 120 < y < H - 120:
            vis.append((x, y))
    print(f"units total {units.get('count')}, visible {len(vis)}")
    if not vis:
        raise SystemExit("no unit on screen to select")

    cx = sum(x for x, _ in vis) / len(vis)
    cy = sum(y for _, y in vis) / len(vis)
    x1, y1 = max(10, cx - 160), max(10, cy - 110)
    x2, y2 = min(W - 10, cx + 160), min(H - 10, cy + 110)
    print(f"box select {x1:.0f},{y1:.0f} -> {x2:.0f},{y2:.0f}")
    d.drag(0, x1, y1, x2, y2)
    time.sleep(0.5)
    s = d.cmd("status")
    print("after select:", s.get("selected"), s.get("input"))

    tx, ty = (cx + 220 if cx < W / 2 else cx - 220), cy
    print(f"right click move at {tx:.0f},{ty:.0f}")
    d.click(1, tx, ty)
    time.sleep(1.0)
    s = d.cmd("status")
    print("after move:", s.get("selected"), s.get("input"))
    d.cmd("virtual off")


if __name__ == "__main__":
    main()
