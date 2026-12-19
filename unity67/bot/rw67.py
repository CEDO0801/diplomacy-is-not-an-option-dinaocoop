"""0.4.0 probe: research window pause, late branch panel, win screen click, on a loaded save (host A, guest B).
Research opens through the game's own player action (act <ResearchPanel action>), like the key or the button,
not through UIViewManager.ToggleResearchPanel (that only shows the panel, no time task).
Win screen: the left click goes in as the game's player action SkipWinLose (TestApi act), like a player's click.
Usage: rw67.py <save> [stages]  (stages: research,branch,win)"""
import re
import sys
import time

from pair67 import call, st, start

SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"
STAGES = set((sys.argv[2] if len(sys.argv) > 2 else "research,branch,win").split(","))
results = []


def res(name, ok, info=""):
    results.append((name, ok, info))
    print(f"[{name}] {'PASS' if ok is True else 'FAIL' if ok is False else 'INFO'} {info}", flush=True)


def until(cond, secs, step=1):
    end = time.time() + secs
    while time.time() < end:
        v = cond()
        if v:
            return v
        time.sleep(step)
    return None


def clock(d):
    return call(d, "sessiontime").get("t") or 0


def runs(d, secs=2.0):
    c0 = clock(d)
    time.sleep(secs)
    return clock(d) - c0 > 0.3


def ti(d):
    x = call(d, "timeinfo")
    return {k: x.get(k) for k in ("ts", "rwin", "speed", "last", "toggleWin")}


a, b, joined = start(SAVE)
res("join", joined)
if not joined:
    sys.exit(1)
time.sleep(5)
en = call(a, "timeinfo enums")
for k in ("tasks", "speeds", "acts", "gstasks"):
    print(f"{k}: {en.get(k)}")
names = re.findall(r"(\w+)=(\d+)", en.get("acts") or "")
rp = "ResearchPanel" if any(n == "ResearchPanel" for n, _ in names) else None
print("research action:", rp)

if "dlc" in STAGES:
    for side, d in (("host", a), ("guest", b)):
        r = call(d, "dlc")
        print(f"dlc {side}: {r}", flush=True)
        res(f"dlc: check answered ({side})", r.get("instance") is True, f"{r.get('check')}")
        for it in r.get("items", []):
            res(f"dlc: {it.get('type')} {it.get('steamId')} ({side})", "INFO", f"{it}")

if "steamjoin" in STAGES:
    for side, d in (("host", a), ("guest", b)):
        s0 = call(d, "steamjoin")
        s1 = call(d, "steamjoin fake 76561190000000042")
        print(f"steamjoin {side}: {s0} -> {s1}")
        res(f"steamjoin: hook installed ({side})", s0.get("installed") is True, f"{s0}")
        res(f"steamjoin: fake request reaches the hook with the friend id ({side})", s1.get("ran", 0) >= 1 and s1.get("last") == "76561190000000042", f"{s1}")
        res(f"steamjoin: connect string read from the raw struct ({side})", "76561190000000042" in str(s1.get("connect", "")), f"{s1}")
        si = call(d, "steamjoin ident 76561190000000043")
        res(f"steamjoin: transport reads a session-request identity ({side})", si.get("id") == "76561190000000043", f"{si}")
        time.sleep(3)
        try:
            s2 = call(d, "steamjoin")
            res(f"steamjoin: game alive after the fake request ({side})", s2.get("installed") is True, f"{s2}")
        except Exception as e:
            res(f"steamjoin: game alive after the fake request ({side})", False, repr(e))

if "gtime" in STAGES:
    # z15h (owner 2026-12-18, point 1): in the normal game both change speed and pause, for both
    ts = lambda d: ti(d).get("ts")
    call(a, "timecmd 3"); time.sleep(2)
    res("gtime: game runs before", runs(a) and runs(b), f"host {ti(a)} guest {ti(b)}")
    steps = (("guest", b, 2, "pause", False), ("guest", b, 3, "speed 1", True), ("guest", b, 5, "speed 3", True),
             ("guest", b, 8, "toggle pause", False), ("host", a, 8, "toggle pause", True), ("host", a, 4, "speed 2", True),
             ("guest", b, 4, "speed 2 again", True), ("guest", b, 3, "speed 1", True))
    prev = None
    for who, d, tc, what, run in steps:
        # the key/button path (player action GameTimeControl); "timecmd" makes the command after the guest's capture
        call(d, f"act GameTimeControl {tc}"); time.sleep(2.5)
        ra, rb, ta, tb = runs(a), runs(b), ts(a), ts(b)
        ok = ra == run and rb == run and (not run or (ta is not None and ta == tb and (tc != 5 or ta > 1.5) and (tc != 3 or abs(ta - 1) < 0.01)))
        res(f"gtime: {who} {what} (key {tc}) -> both {'run' if run else 'paused'}, same speed", ok,
            f"host runs {ra} ts {ta} | guest runs {rb} ts {tb}")
    call(a, "timecmd 3"); time.sleep(1)

REPS = next((int(x[8:]) for x in STAGES if x.startswith("research") and x[8:].isdigit()), 1)
if any(x.startswith("research") for x in STAGES) and rp:
    for rep in range(REPS):
        print(f"---- research round {rep + 1}/{REPS}", flush=True)
        def act(d):
            return call(d, f"act {rp}")

        call(a, "timecmd 3"); time.sleep(2)
        print("start: host", ti(a), "guest", ti(b))
        res("research: game runs before", runs(a) and runs(b))
        for who, d in (("host", a), ("guest", b)):
            print(f"{who} act:", act(d)); time.sleep(2.5)
            print(f"{who} opened: host {ti(a)} guest {ti(b)}")
            res(f"research: {who} opens -> host paused", not runs(a))
            res(f"research: {who} opens -> guest paused", not runs(b))
            act(d); time.sleep(2.5)
            print(f"{who} closed: host {ti(a)} guest {ti(b)}")
            res(f"research: {who} closes -> host runs", runs(a))
            res(f"research: {who} closes -> guest runs", runs(b))
        act(a); time.sleep(1.5); act(b); time.sleep(1.5)
        act(a); time.sleep(2.5)
        print("host closed, guest open:", ti(a), ti(b))
        res("research: guest still open after host closed -> host paused", not runs(a))
        act(b); time.sleep(2.5)
        print("both closed:", ti(a), ti(b))
        res("research: both closed -> host runs", runs(a))
        act(a); time.sleep(2)
        for tc in (3, 5):
            call(b, f"timecmd {tc}"); time.sleep(2.5)
            res(f"research: guest speed {tc} during host window -> both stay paused", not runs(a) and not runs(b))
        act(a); time.sleep(2.5)
        print("host closed after presses:", ti(a), ti(b))
        res("research: host closed after guest presses -> both run", runs(a) and runs(b))
        call(a, "timecmd 3"); time.sleep(1)
        # 0.4.2: the guest's window holds both, whoever presses a speed key, and both run on after it closes
        act(b); time.sleep(2.5)
        print("guest window (pause run):", ti(a), ti(b))
        res("research: guest window -> both paused (pause run)", not runs(a) and not runs(b))
        for who, d in (("host", a), ("guest", b)):
            for tc in (3, 5):
                call(d, f"timecmd {tc}"); time.sleep(2.5)
                res(f"research: {who} speed {tc} during guest window -> both stay paused", not runs(a) and not runs(b))
        act(b); time.sleep(2.5)
        print("guest closed after presses:", ti(a), ti(b))
        res("research: guest closed after presses -> both run", runs(a) and runs(b))
        call(a, "timecmd 3"); time.sleep(1)

if "branch" in STAGES:
    P = lambda d, op="state": call(d, f"branchpanel {op}")
    gshow = P(b, "show"); time.sleep(2)
    P(b, "left"); time.sleep(1); P(b, "right"); time.sleep(1)
    gafter = P(b)
    res("branch: guest panel opens", gshow.get("open") is True, f"{gshow}")
    res("branch: guest clicks blocked (open, no confirm)", gafter.get("open") is True and not gafter.get("confirm"), f"{gafter}")
    P(a, "show"); time.sleep(2); P(a, "close"); time.sleep(4)
    gstay = P(b)
    res("branch: host stay closes the guest panel", gstay.get("open") is False, f"{gstay}")
    P(a, "show"); time.sleep(2); P(a, "close"); time.sleep(3)
    P(b, "show"); time.sleep(4)
    glate = P(b)
    res("branch: late guest panel closes by itself", glate.get("open") is False, f"{glate}")

if "win" in STAGES:
    SKIP = "act SkipWinLose"  # 0.4.1: the left click as the game's own player action (was the command entity)

    def wl(d):
        return call(d, "winlose")

    def shown(d, secs=30):
        return until(lambda: (lambda c: c.get("open") and c.get("panel"))(wl(d)), secs)

    call(a, "timecmd 3"); time.sleep(2)
    print("endmission win:", call(a, "endmission win"))
    ho, go = shown(a), shown(b)
    res("win: screen on the host", bool(ho), f"{wl(a)}")
    res("win: screen on the guest", bool(go), f"{wl(b)}")
    if ho and go:
        print("guest click:", call(b, SKIP)); time.sleep(4)
        gw = wl(b)
        res("win: guest click leaves the guest screen open", gw.get("panel") is True, f"{gw}")
        res("win: guest click leaves the host screen open", wl(a).get("panel") is True)
        print("host click:", call(a, SKIP))
        seen = []
        for _ in range(8):
            ha, hb = wl(a), wl(b)
            seen.append((ha.get("open"), ha.get("panel"), hb.get("open"), hb.get("panel"), st(a).get("scene"), st(b).get("scene")))
            time.sleep(4)
        print("after host click (host open/panel, guest open/panel, scenes):", seen)
        res("win: host click closes the host screen", seen[-1][1] is False or seen[-1][4] != "GameWorld", f"{seen[-1]}")
        res("win: host click closes the guest screen", seen[-1][3] is False or seen[-1][5] != "GameWorld", f"{seen[-1]}")
    print("alive host", st(a), "guest", st(b))

npass = sum(1 for r in results if r[1] is True)
nfail = sum(1 for r in results if r[1] is False)
print(f"==== {npass} pass / {nfail} fail")
for r in results:
    print(f"  {'PASS' if r[1] is True else 'FAIL' if r[1] is False else 'INFO'} {r[0]}: {r[2]}")
