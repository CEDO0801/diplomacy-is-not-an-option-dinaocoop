"""Shared start for the 0.4.0 two-copy bots: host A loads a save and continues, guest B (-coop guest) joins through
the mod's save transfer. Test copies only (ports 47811/47812)."""
import time

from drv import wait_port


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


def start(save):
    """Returns (a, b, joined)."""
    t0 = time.time()
    a = wait_port(47811, 300)
    b = wait_port(47812, 300)
    print(f"drivers up after {time.time() - t0:.0f} s  A {st(a)}  B {st(b)}")
    end = time.time() + 180
    while time.time() < end and not a.cmd("saves").get("ok"):
        time.sleep(2)
    a.cmd(f"log pair67 load {save}")
    if save.startswith("endless:"):  # "endless:<missionId>": new endless game (waves), see the probe's "missions"
        print("A missions:", a.cmd("missions").get("endless", "")[:300])
        print("A endless:", a.cmd(f"endless {save.split(':')[1]}"))
    elif save.startswith("sandbox:"):  # "sandbox:<preset>": new sandbox game with the attacks of wave preset N
        time.sleep(5)
        print("A sbstart state:", a.cmd("sbstart state"))
        print("A sbstart go:", a.cmd(f"sbstart go {save.split(':')[1]}"))
    else:
        print("A load:", a.cmd(f"load {save}"))
    end = time.time() + 240
    while time.time() < end:
        r = a.cmd("continue")
        if r.get("ok"):
            print(f"A continue ok after {time.time() - t0:.0f} s")
            break
        sa = st(a)
        if r.get("error") == "no loading screen" and sa.get("scene") == "GameWorld" and not sa.get("loading") and sa.get("coopWorld"):
            # cj9: the loading screen was already gone (the game went on by itself), the host world runs
            print(f"A in the game without a loading screen after {time.time() - t0:.0f} s: {sa}")
            break
        time.sleep(2)
    else:
        print("A NO CONTINUE:", r, st(a))
        return a, b, False
    if save.startswith("endless:") or save.startswith("sandbox:"):
        # endless maps start paused after the intro: unpause with the normal speed command
        # (Unity's timeScale stays 1, the game clock stands: the host's join save waits for a running clock)
        time.sleep(3)
        print("A clock:", a.cmd("sessiontime"), "unpause:", a.cmd("timecmd 3"))
        time.sleep(3)
        print("A clock:", a.cmd("sessiontime"))
    # a new game opens the mission briefing (MissionPanel, OK button; UIState.missionPanelOpened). A player clicks OK;
    # left open it blocks the host's pings (en8/sbn4, mp1 screenshot). Close it like the OK button.
    time.sleep(2)
    mp = call(a, "mpanel")
    if mp.get("flag"):
        print("A mission briefing open, closing it like OK:", call(a, "mpanel toggle").get("ok"), "->", call(a, "mpanel").get("flag"))
    t1 = time.time()
    last = None
    while time.time() < t1 + 300:
        sb = st(b)
        if sb != last:
            print(f"  B t+{time.time() - t1:4.0f}s {sb}")
            last = sb
        if sb.get("dead"):
            print("B stopped answering")
            return a, b, False
        if sb["scene"] == "GameWorld" and not sb["loading"] and (sb["timeScale"] or 0) > 0:
            print(f"guest joined after {time.time() - t1:.0f} s")
            return a, b, True
        if sb["loading"]:
            b.cmd("continue")
        time.sleep(3)
    print("guest did not join")
    return a, b, False


def economy(d):
    e = call(d, "economy")
    out = {}
    for kv in e.get("economy", "").split():
        k, v = kv.split("=", 1)
        out[k] = v
    return out, e
