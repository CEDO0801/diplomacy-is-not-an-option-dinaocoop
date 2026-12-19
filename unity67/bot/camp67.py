"""0.4.0 campaign acceptance (port of the 0.3.8 test_campflow038): both copies start in the main menu.
A: host opens the campaign map -> the guest's menu follows (CampaignFlow).
B: host starts a campaign mission with a start cutscene -> the guest plays it too; a guest skip is blocked
   (CutSkipSync, notice on the co-op overlay); the host's skip ends both; the guest ends up in the game.
F: herd animals (Boid) on the guest where the host's are.
R: research window pauses both, whoever opens it; guest speed presses during the host's window change nothing.
C: branch panel (ChoiceSync): guest clicks blocked, the host's "stay" closes the guest's panel, a late guest panel closes.
W: win screen (WinBridge/winwait): host ends the mission -> screen on both; guest click leaves it; host click closes both.
Test copies only (ports 47811/47812). Arg 1: unused (save), arg 2: "<mission id or auto>[:research,branch,win]"."""
import math
import sys
import time

from drv import wait_port
from pair67 import call, st

ARG = sys.argv[2] if len(sys.argv) > 2 else "auto"
MISSION, _, STAGES = ARG.partition(":")
STAGES = set(x for x in STAGES.split(",") if x)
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


t0 = time.time()
a = wait_port(47811, 300)
b = wait_port(47812, 300)
ok = until(lambda: st(a).get("scene") == "MainMenu" and st(b).get("scene") == "MainMenu" and call(a, "saves").get("ok") and call(b, "saves").get("ok"), 240)
print(f"menus after {time.time() - t0:.0f} s: A {st(a)} B {st(b)}")
if not ok:
    res("both in the main menu", False)
    sys.exit(1)
time.sleep(8)

# --- A: campaign map
g0 = call(b, "campmap state").get("open")
print("host campmap open:", call(a, "campmap open 0"))
g1 = until(lambda: call(b, "campmap state").get("open") is True, 15, 1)
res("guest follows the host onto the campaign map", g1 is True, f"guest before {g0} after {call(b, 'campmap state')}")

# --- B: start cutscene
camp = call(a, "campaign").get("list", "").split("~")
print("campaign:", " | ".join(camp[:8]))
withcut = [int(x.split()[0]) for x in camp if x.split() and x.split()[0].lstrip("-").isdigit() and "ONLYCUTSCENE" not in x and " cutscene " in x]
M = int(MISSION) if MISSION.lstrip("-").isdigit() else (withcut[0] if withcut else None)
if M is None:
    res("mission with a start cutscene", False, "none found")
    sys.exit(1)
print(f"mapstart {M}:", call(a, f"mapstart {M}"))
hp = until(lambda: (st(a).get("scene") == "GameWorld" and playing(a)) or (call(a, "continue").get("ok") and False), 240)
gp = until(lambda: playing(b), 60, 1)
print("cutscene host", playing(a), call(a, "cutscene state"), "guest", gp, call(b, "cutscene state"))
res("start cutscene on the host", hp is True)
res("start cutscene on the guest", gp is True)
if gp:
    call(b, "cutscene skip"); time.sleep(0.8)
    btn = call(b, "coopui buttons").get("result", "")
    print("guest overlay:", btn[:200])
    res("guest skip blocked: still playing", playing(b) is True)
    res("notice 'Nur der Host kann' on the overlay", "Nur der Host kann" in btn)
    time.sleep(3)
    call(a, "cutscene skip")
    ea = until(lambda: playing(a) is False, 20, 1)
    eb = until(lambda: playing(b) is False, 20, 1)
    res("host skip ends both", bool(ea) and bool(eb), f"host {playing(a)} guest {playing(b)}")

# guest in the game (the mission may start paused: unpause through the host)
gs = None
for i in range(80):
    if i % 10 == 0:
        call(a, "continue")
        if (call(a, "sessiontime").get("t") or 0) < 1:
            call(a, "timecmd 3")
    gs = st(b)
    if gs.get("scene") == "GameWorld" and not gs.get("loading") and (gs.get("timeScale") or 0) > 0:
        break
    call(b, "continue")
    time.sleep(3)
res("guest in the game", (gs or {}).get("scene") == "GameWorld", f"{gs}")

# --- F: herd animals
def boids(d):
    out = []
    for i in str(call(d, "find Boid 3000").get("ids", "")).split():
        p = call(d, f"pos {i}")
        if p.get("ok"):
            out.append((p["x"], p["z"]))
    return out


time.sleep(10)
h1, g1 = boids(a), boids(b)
time.sleep(5)
h2, g2 = boids(a), boids(b)


def moved(p, q):
    return sum(1 for x in p if min((math.dist(x, y) for y in q), default=0) > 0.5)


nd = sorted(min((math.dist(x, y) for y in h2), default=99) for x in g2)
print(f"boids host {len(h1)} guest {len(g1)}; guest moved {moved(g2, g1)}, host moved {moved(h2, h1)}; nearest max {nd[-1] if nd else None}")
if h2:
    res("same boid count", len(h2) == len(g2), f"{len(h2)} / {len(g2)}")
    res("guest boids where the host's are (within 8 m)", bool(nd) and nd[-1] < 8, f"max {nd[-1] if nd else None:.1f}" if nd else "")
else:
    res("boids", None, "no herd animals on this map")
print("units:", call(a, "census").get("n"), call(b, "census").get("n"))
# camp6: after the start cutscene the host's research did not open and the pause did not end: the mission
# briefing (MissionPanel, OK button) may be open on the host, as after a new endless/sandbox start (mp1)
for who, d in (("host", a), ("guest", b)):
    print(f"{who} uistate:", call(d, "uistate"), "mpanel:", call(d, "mpanel"))
if call(a, "mpanel").get("flag"):
    print("host mission briefing open, closing it like OK:", call(a, "mpanel toggle").get("ok"), "->", call(a, "mpanel").get("flag"))
    time.sleep(2)
    print("host uistate after OK:", call(a, "uistate"))


# --- R: research window
def clock(d):
    return call(d, "sessiontime").get("t") or 0


def runs(d, secs=2.0):
    c0 = clock(d)
    time.sleep(secs)
    return clock(d) - c0 > 0.3


def logtail_b(pat, n=1):
    import re
    try:
        lines = [l.strip()[19:200] for l in open("D:/coop-test/dinao-u67/B-rel/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if re.search(pat, l)]
    except OSError:
        return []
    return lines[-n:]


def rw(d):
    return call(d, "rpanel")


if "research" in STAGES:
    call(a, "timecmd 3"); time.sleep(2)
    res("research: game runs before", runs(a) and runs(b))
    for who, d in (("host", a), ("guest", b)):
        call(d, "act ResearchPanel"); time.sleep(2.5)
        print(f"{who} opened: host {rw(a)} guest {rw(b)}")
        res(f"research: {who} opens -> host paused", not runs(a))
        res(f"research: {who} opens -> guest paused", not runs(b))
        call(d, "act ResearchPanel"); time.sleep(2.5)
        print(f"{who} closed: host {rw(a)} guest {rw(b)}")
        res(f"research: {who} closes -> host runs", runs(a))
        res(f"research: {who} closes -> guest runs", runs(b))
    call(a, "act ResearchPanel"); time.sleep(1.5); call(b, "act ResearchPanel"); time.sleep(1.5)
    call(a, "act ResearchPanel"); time.sleep(2.5)
    res("research: guest still open after host closed -> host paused", not runs(a))
    call(b, "act ResearchPanel"); time.sleep(2.5)
    res("research: both closed -> host runs", runs(a))
    call(a, "act ResearchPanel"); time.sleep(2)
    for tc in (3, 5):
        call(b, f"timecmd {tc}"); time.sleep(2.5)
        res(f"research: guest speed {tc} during host window -> both stay paused", not runs(a) and not runs(b))
    call(a, "act ResearchPanel"); time.sleep(2.5)
    res("research: host closed after guest presses -> both run", runs(a) and runs(b))
    call(a, "timecmd 3"); time.sleep(1)

# --- C: branch panel
if "branch" in STAGES:
    P = lambda d, op="state": call(d, f"branchpanel {op}")
    gshow = P(b, "show"); time.sleep(2)
    P(b, "left"); time.sleep(1); P(b, "right"); time.sleep(1)
    gafter = P(b)
    print("branch guest show", gshow, "after clicks", gafter)
    res("branch: guest panel opens", gshow.get("open") is True, f"{gshow}")
    res("branch: guest clicks blocked (open, no confirm)", gafter.get("open") is True and not gafter.get("confirm"), f"{gafter}")
    P(a, "show"); time.sleep(2); P(a, "close"); time.sleep(4)
    gstay = P(b)
    res("branch: host stay closes the guest panel", gstay.get("open") is False, f"{gstay}")
    P(a, "show"); time.sleep(2); P(a, "close"); time.sleep(3)
    P(b, "show"); time.sleep(4)
    glate = P(b)
    res("branch: late guest panel closes by itself", glate.get("open") is False, f"{glate}")
    print("host panel", P(a), "alive", st(a).get("scene"), st(b).get("scene"))

# --- W: win screen
if "win" in STAGES:
    def wl(d):
        return call(d, "winlose")

    def both(d, secs=30):
        return until(lambda: (lambda c: c.get("open") and c.get("panel"))(wl(d)), secs, 1)

    call(a, "timecmd 3"); time.sleep(2)
    print("endmission win:", call(a, "endmission win"))
    ho, go = both(a), both(b)
    res("win: screen on the host", bool(ho), f"{wl(a)}")
    res("win: screen on the guest", bool(go), f"{wl(b)}")
    if ho and go:
        call(b, "act SkipWinLose"); time.sleep(4)
        gw = wl(b)
        res("win: guest click leaves the guest screen open", gw.get("panel") is True, f"{gw}")
        res("win: guest click leaves the host screen open", wl(a).get("panel") is True)
        call(a, "act SkipWinLose")
        seen = []
        for _ in range(8):
            seen.append((wl(a).get("open"), wl(b).get("open"), st(a).get("scene"), st(b).get("scene")))
            time.sleep(4)
        print("after host click:", seen)
        host_left = seen[-1][0] is False or seen[-1][2] != "GameWorld"
        guest_left = seen[-1][1] is False or seen[-1][3] != "GameWorld"
        # camp5/camp7 (new campaign, mission 0): the host's own game stays on the win screen after its click too
        # (the guest log shows "guest follows the host off the win screen"); rw1 (loaded save) left on both
        res("win: host click closes the guest screen", guest_left if host_left else None,
            f"{seen[-1]}" + ("" if host_left else " - the host's own win screen stayed as well (game, mission 0); "
                             + " | ".join(logtail_b(r"follows the host off the win screen"))))
    print("alive host", st(a), "guest", st(b))

npass = sum(1 for r in results if r[1] is True)
nfail = sum(1 for r in results if r[1] is False)
print(f"==== {npass} pass / {nfail} fail")
for r in results:
    print(f"  {'PASS' if r[1] is True else 'FAIL' if r[1] is False else 'INFO'} {r[0]}: {r[2]}")
