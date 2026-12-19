"""Shared bot helpers: boot a copy into a save and parse driver answers."""
import time

from drv import Driver, wait_port


def until(d, pred, seconds, what, every=2.0):
    end = time.time() + seconds
    s = None
    while time.time() < end:
        s = d.cmd("status")
        if pred(s):
            return s
        time.sleep(every)
    raise SystemExit(f"timeout waiting for {what}: {s}")


def boot(port, save, press_continue=True):
    """Wait for the main menu, load `save`, press continue, wait until the game runs."""
    d = wait_port(port)
    s = d.cmd("status")
    if s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0:
        return d  # already in a running game (re-used copy)
    until(d, lambda s: s.get("scene") == "MainMenu", 150, f"main menu on {port}")
    for _ in range(40):
        if d.cmd("saves").get("ok"):
            break
        time.sleep(2)
    r = d.cmd(f"endless {save.split(':')[1]}") if save.startswith("endless:") else d.cmd(f"load {save}")
    if not r.get("ok"):
        raise SystemExit(f"load failed on {port}: {r}")
    if press_continue:
        end = time.time() + 180
        while time.time() < end:
            if d.cmd("continue").get("ok"):
                break
            time.sleep(2)
        else:
            raise SystemExit(f"no continue on {port}")
        # endless maps start paused after the intro: unpause with the normal speed command
        for _ in range(10):
            if d.cmd("status").get("timeScale", 0) > 0:
                break
            time.sleep(2)
        else:
            d.cmd("timecmd 3")
        until(d, lambda s: s.get("timeScale", 0) > 0, 60, f"game running on {port}")
    return d


def parse_units(answer):
    """'idx:ver@x,z->sx,sy; ...' -> list of (idx, ver, x, z, sx, sy)."""
    out = []
    for part in answer.get("units", "").split(";"):
        part = part.strip()
        if "@" not in part:
            continue
        ident, rest = part.split("@")
        idx, ver = (int(v) for v in ident.split(":"))
        world, screen = rest.split("->")
        x, z = (float(v) for v in world.split(","))
        sx, sy = (float(v) for v in screen.split(","))
        out.append((idx, ver, x, z, sx, sy))
    return out


def guest_log():
    """Guest B's coop log: inside the Sandboxie box when B runs there (Steam tests), else the copy itself."""
    import os
    paths = ["D:/Sandbox/" + os.environ.get("USERNAME", "") + "/Steam2/drive/D/coop-test/dinao/B/BepInEx/dinao_coop.log", "D:/coop-test/dinao/B/BepInEx/dinao_coop.log"]
    paths = [p for p in paths if os.path.exists(p)]
    return max(paths, key=os.path.getmtime)


def visuals(d, x, z, r):
    """What is drawn near (x, z): Counter of 'mesh|material' plus the raw item list (driver 'visuals')."""
    from collections import Counter
    v = d.cmd(f"visuals {x:.2f} {z:.2f} {r:.2f}")
    items = [i for i in v.get("items", "").split(" ;; ") if i]
    return Counter("|".join(i.split("|")[:2]) for i in items), items


def visual_diff(a, b, x, z, r, label=""):
    """Prints mesh kinds whose count differs between host a and guest b near (x, z). Returns the differing kinds."""
    ca, ia = visuals(a, x, z, r)
    cb, ib = visuals(b, x, z, r)
    diff = {k: (ca.get(k, 0), cb.get(k, 0)) for k in set(ca) | set(cb) if ca.get(k, 0) != cb.get(k, 0)}
    print(f"visuals {label}: host {sum(ca.values())} guest {sum(cb.values())}, differ: " +
          (", ".join(f"{k} {h}/{g}" for k, (h, g) in sorted(diff.items())) or "none"))
    return diff, ia, ib
