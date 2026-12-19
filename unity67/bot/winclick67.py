"""0.4.1 win screen with a player-like left click (owner 2026-12-14: DINAO has no "continue" button, a left click
anywhere leaves the win screen). The click is a player's left click in the screen centre through the UI event
system (TestApi "screenclick": raycast like the real mouse, then the hit's click handler). The game's key table binds
SkipWinLose only to Return/Space; the mouse click reaches UIViewManager.SkipWinLoseWithCheck through the win screen UI.
Usage: winclick67.py <ignored> "<mission>[:pair]"   mission: 0 = first mission of a new campaign, or a mission id.
solo: copy A only, started with -coop solo (no co-op systems): does the game leave the win screen on a click?
pair: host A + guest B: guest click waits (screen stays on both, notice), host click closes both."""
import re
import sys
import time

from drv import wait_port
from pair67 import call, st

ARG = sys.argv[2] if len(sys.argv) > 2 else "0"
MISSION, _, MODE = ARG.partition(":")
PAIR = MODE == "pair"
results = []


def res(name, ok, info=""):
    results.append((name, ok, info))
    print(f"[{name}] {'PASS' if ok is True else 'FAIL' if ok is False else 'INFO'} {info}", flush=True)


def until(cond, secs, step=2):
    end = time.time() + secs
    while time.time() < end:
        v = cond()
        if v:
            return v
        time.sleep(step)
    return None


def playing(d):
    return call(d, "cutscene state").get("inPlay")


def wl(d):
    return call(d, "winlose")


def state(d):
    w, s = wl(d), st(d)
    return {"open": w.get("open"), "panel": w.get("panel"), "scene": s.get("scene"), "cut": playing(d),
            "map": call(d, "campmap state").get("open")}


def left(x):
    return x["panel"] is False or x["scene"] != "GameWorld"


def end(code=0):
    npass = sum(1 for r in results if r[1] is True)
    nfail = sum(1 for r in results if r[1] is False)
    print(f"==== {npass} pass / {nfail} fail")
    for r in results:
        print(f"  {'PASS' if r[1] is True else 'FAIL' if r[1] is False else 'INFO'} {r[0]}: {r[2]}")
    sys.exit(code)


def logtail(port_dir, pat):
    try:
        with open(port_dir, encoding="utf-8", errors="replace") as f:
            return [ln.strip() for ln in f if re.search(pat, ln)][-4:]
    except OSError:
        return []


t0 = time.time()
a = wait_port(47811, 300)
b = wait_port(47812, 300) if PAIR else None
dev = [a] + ([b] if PAIR else [])
ok = until(lambda: all(st(d).get("scene") == "MainMenu" and call(d, "saves").get("ok") for d in dev), 240)
print(f"menus after {time.time() - t0:.0f} s:", [st(d) for d in dev])
if not ok:
    res("in the main menu", False)
    end(1)
time.sleep(8)

print("campmap open:", call(a, "campmap open 0"))
time.sleep(3)
M = int(MISSION)
print(f"mapstart {M}:", call(a, f"mapstart {M}"))
until(lambda: st(a).get("scene") == "GameWorld", 240)
# skip the start cutscene(s) and get into the running mission
for i in range(60):
    if playing(a):
        call(a, "cutscene skip")
    call(a, "continue")
    if PAIR:
        if playing(b):
            call(b, "cutscene skip")
        call(b, "continue")
    sa = st(a)
    sb = st(b) if PAIR else {"scene": "GameWorld", "loading": False}
    if sa.get("scene") == "GameWorld" and not playing(a) and sb.get("scene") == "GameWorld" and not sb.get("loading") \
            and (not PAIR or not playing(b)) and (call(a, "sessiontime").get("t") or 0) > 1:
        break
    if (call(a, "sessiontime").get("t") or 0) < 1:
        call(a, "timecmd 3")
    time.sleep(3)
res("in the mission", st(a).get("scene") == "GameWorld", f"host {st(a)}" + (f" guest {st(b)}" if PAIR else ""))
hk = call(a, "hotkeys SkipWinLose")
print("key table SkipWinLose:", hk)
keys = sorted({(e.get("rawSource"), e.get("rawButton")) for e in hk.get("list") or []}, key=str)
print(f"[SkipWinLose keys: {keys}] INFO (the mouse click goes through the win screen's UI, see screenclick)")
CLICKS = []


def click(d, who):
    """A player's left click in the screen centre through the UI event system (raycast + the hit's click handler)."""
    r_ = call(d, "screenclick")
    print(f"{who} left click (screenclick):", r_)
    CLICKS.append((who, r_.get("via"), r_.get("hits")))
    return r_


call(a, "timecmd 3")
time.sleep(5)

print("endmission win:", call(a, "endmission win"))
ho = until(lambda: (lambda c: c.get("open") and c.get("panel"))(wl(a)), 40, 1)
res("win screen on the host", bool(ho), f"{state(a)}")
if PAIR:
    go = until(lambda: (lambda c: c.get("open") and c.get("panel"))(wl(b)), 40, 1)
    res("win screen on the guest", bool(go), f"{state(b)}")
if not ho:
    end(1)
time.sleep(4)  # the game takes clicks only after the screen is fully up (winLoseUiShowDelay)

if PAIR:
    click(b, "guest"); time.sleep(5)
    gs, hs = state(b), state(a)
    res("guest click: guest screen stays (waits for the host)", gs["panel"] is True and gs["scene"] == "GameWorld", f"{gs}")
    res("guest click: host screen stays", hs["panel"] is True and hs["scene"] == "GameWorld", f"{hs}")
    print("guest esc/cancel:", call(b, "act CurrentCancel")); time.sleep(4)
    gs2 = state(b)
    res("guest cancel key: guest screen stays as well", gs2["panel"] is True and gs2["scene"] == "GameWorld", f"{gs2}")

hc = click(a, "host")
res("the host click hits a click handler on the win screen", hc.get("via", "none") != "none", f"{hc}")
# mission 0 (and other missions with an outro): the click starts the end cutscene first, the win panel stays
# behind it; the game leaves the win screen when the outro ends or is skipped. Follow it to the end.
seen = []
for _ in range(10):
    x = state(a)
    y = state(b) if PAIR else None
    seen.append((x, y))
    if left(x) and (not PAIR or left(y)) or x["cut"] and (not PAIR or y["cut"]):
        break
    time.sleep(2)
for s_ in seen:
    print("after host click:", s_)
hx, gx = seen[-1]
res("host click advances the host (outro starts or screen closes)" if PAIR else
    "click advances (outro starts or screen closes, single player)", left(hx) or bool(hx["cut"]), f"{hx}")
if PAIR:
    res("host click advances the guest as well", left(gx) or bool(gx["cut"]), f"{gx}")
outro = bool(hx["cut"])
if outro:
    # does the outro run on its own (time advances)? watch 20 s, then the host skips it like a player
    t1 = call(a, "cutscene state").get("dir"); time.sleep(10); t2 = call(a, "cutscene state").get("dir")
    print("outro host director:", t1, "->", t2, (" guest:" + str(call(b, "cutscene state").get("dir"))) if PAIR else "")
    res("outro plays (director time advances)", t1 != t2, f"{t1} -> {t2}")
    if PAIR:
        print("guest skip (should be refused, outro continues):", call(b, "cutscene skip")); time.sleep(3)
        res("guest cannot skip the outro alone", bool(playing(b)) and bool(playing(a)), f"host {state(a)} guest {state(b)}")
    print("host skip:", call(a, "cutscene skip"))
    fin = until(lambda: left(state(a)) and (not PAIR or left(state(b))), 60, 2)
    if not fin:
        # still on the panel after the outro: a second left click as the player would do
        click(a, "host (second)")
        fin = until(lambda: left(state(a)) and (not PAIR or left(state(b))), 60, 2)
hx = state(a); gx = state(b) if PAIR else None
print("after the outro: host", hx, "guest", gx)
res("host leaves the win screen" if PAIR else "win screen closes (single player)", left(hx), f"{hx}")
if PAIR:
    res("guest leaves the win screen with the host", left(gx), f"{gx}")
    time.sleep(10)
    fa, fb = state(a), state(b)
    print("10 s later host", fa, "guest", fb)
    res("host and guest end in the same place", (fa["scene"], fa["map"], bool(fa["cut"])) == (fb["scene"], fb["map"], bool(fb["cut"])),
        f"host {fa} guest {fb}")
print("alive", [st(d) for d in dev])
end()
