"""0.4.1 singleton check, copy A alone (port 47811): load each save in turn and see whether the game gets to its loading
screen and into a running world. Works with the probe alone (no co-op mod) and with the mod in solo mode.
args: <saves separated by ';'> [savecycle]
  savecycle: after the first save is running, save it as 'sesstest-nomod' (needs the mod's test API, solo) and load
  that save again (plain save and load without a co-op session)."""
import sys
import time

from drv import wait_port

SAVES = [s.strip() for s in (sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start").split(";") if s.strip()]
CYCLE = len(sys.argv) > 2 and "savecycle" in sys.argv[2]


def call(d, c):
    try:
        return d.cmd(c)
    except (OSError, ValueError) as e:
        return {"ok": False, "dead": True, "error": f"{type(e).__name__}: {e}"}


def st(d):
    s = call(d, "status")
    if s.get("dead"):
        return {"dead": True}
    return {k: s.get(k) for k in ("scene", "timeScale", "fps", "loading")}


def menu_ready(d, secs=180):
    end = time.time() + secs
    while time.time() < end:
        if call(d, "saves").get("ok") and st(d).get("scene") == "MainMenu":
            return True
        time.sleep(2)
    return False


def load_one(d, name):
    t0 = time.time()
    call(d, f"log nomod67 load {name}")
    r = call(d, f"load {name}")
    print(f"load '{name}': {r}")
    cont = None
    end = time.time() + 240
    while time.time() < end:
        r = call(d, "continue")
        if r.get("ok"):
            cont = time.time() - t0
            break
        if r.get("dead"):
            break
        time.sleep(2)
    if cont is None:
        print(f"RESULT '{name}': NO CONTINUE ({r.get('error')}) {st(d)}")
        return False
    time.sleep(15)
    s = st(d)
    ok = s.get("scene") == "GameWorld" and not s.get("loading") and (s.get("timeScale") or 0) > 0
    print(f"RESULT '{name}': continue after {cont:.0f} s, world running {ok} {s}")
    return ok


a = wait_port(47811, 300)
print("probe up", st(a))
if not menu_ready(a):
    print("menu not ready", st(a)); sys.exit(2)
print("saves:", call(a, "saves").get("saves"))
for i, name in enumerate(SAVES):
    if i > 0:
        print("tomenu:", call(a, "tomenu"))
        if not menu_ready(a):
            print("menu not ready after tomenu", st(a)); break
    ok = load_one(a, name)
    if i == 0 and CYCLE and ok:
        print("save:", call(a, "sesssave sesstest-nomod"))
        time.sleep(5)
        print("tomenu:", call(a, "tomenu"))
        if menu_ready(a):
            load_one(a, "sesstest-nomod")
print("done", st(a))
