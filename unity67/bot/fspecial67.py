"""0.4.3 challenge maps (Special Missions, MissionType.Block): both copies start in the main menu (run-fpair, empty -Save).
Arg 2: "<mission id|list>[:stages]"; stages (comma list, default all): block,start,eq,time,save,load,lose,win.
"list": only print the special missions (probe 'specials') and stop.
Needs DinaoProbe67 with 'specials'/'spstart'. Test copies only (ports 47811/47812)."""
import sys
import time

import sync_check
from drv import wait_port
from fsesslib67 import Mark, both_in_game, call, clock, dead, finish, menus, res, save_names, ss, st, until
from pair67 import economy
import fsesslib67 as _fl
import shutil as _sh


def finish(extra="", _f=finish):  # keep the full mod logs of both copies (out files hold only 150 lines)
    try:
        dst = f"{_fl.ROOT}/keptlogs"; os.makedirs(dst, exist_ok=True)
        tag = time.strftime("%H%M%S")
        for c in ("A", "B"):
            for k in ("coop", "out"):
                _sh.copyfile(f"{_fl.ROOT}/{_fl.PAIR.get(c, c)}-rel/BepInEx/{_fl.FILES[k]}", f"{dst}/{ARG.split(':')[0]}-{tag}-{c}-{k}.log")
    except Exception as e:  # noqa: BLE001
        print("keep logs:", e)
    _f(extra)

ARG = sys.argv[2] if len(sys.argv) > 2 else "list"
MISSION, _, STG = ARG.partition(":")
ALL = ["block", "start", "eq", "time", "save", "load", "lose", "win"]
STAGES = set(x for x in STG.split(",") if x) or set(ALL)
TEST_SAVE = "sesstest_fspecial67"

import os
PA, PB = (47813, 47814) if os.environ.get("DINAO_PAIR") == "2" else (47811, 47812)
a = wait_port(PA, 300)
b = wait_port(PB, 300)
ok = menus(a, b)
import loadlock
loadlock.release("both copies in the main menu", force=True)
res("0", "both in the main menu", bool(ok), f"A {st(a)} B {st(b)}")
if not ok:
    dead(("A", a), ("B", b))
    finish()
time.sleep(8)
cs = ss(b)
res("0", "guest connected", cs.get("connected") is True and cs.get("role") == "Guest", f"{cs.get('role')} {cs.get('connected')}")

sp = call(a, "specials")
print("specials:", sp)
lst = [x for x in (sp.get("list") or "").split("~") if x]
for x in lst:
    print("  ", x)
if MISSION in ("list", ""):
    finish()
M = int(MISSION.replace("id", "", 1))
D = int(next((x[2:] for x in STAGES if x.startswith("d=") and x[2:].isdigit()), "0"))


def alive():
    if dead(("A", a), ("B", b)):
        finish("a copy died")


def runs(d, secs=3.0):
    c0 = clock(d)
    time.sleep(secs)
    return clock(d) - c0 > 0.3


def playing(d):
    return call(d, "cutscene state").get("inPlay")


def census_n(d):
    s = call(d, "census").get("list") or ""
    return sum(1 for x in s.split(";") if len(x.split()) >= 5 and x.split()[4] == "1")


# ------------------------------------------------------------------ the guest cannot start a special mission
if "block" in STAGES:
    m = Mark()
    n0 = call(b, "sessnotice Der Host wählt und startet die Challenge").get("hits", 0)
    r = call(b, f"spstart {M} {D}")
    time.sleep(1.5)
    n1 = call(b, "sessnotice Der Host wählt und startet die Challenge")
    blk = m.wait("B", r"campflow: guest special mission start blocked", 6)
    time.sleep(3)
    res("sp", "guest spstart blocked (mod log)", bool(blk), f"spstart {r}")
    res("sp", "guest notice 'Der Host wählt und startet die Challenge-Mission.'", (n1.get("hits") or 0) > n0, f"{n0} -> {n1.get('hits')} {n1.get('texts')}")
    res("sp", "guest stays in its menu", st(b).get("scene") == "MainMenu" and not st(b).get("loading"), f"{st(b)}")
    res("sp", "host untouched", st(a).get("scene") == "MainMenu", f"{st(a).get('scene')}")
    alive()

# ------------------------------------------------------------------ host starts it, the guest follows
loadlock.acquire(f"mission {M} start")
m = Mark()
r = call(a, f"spstart {M} {D}")
print(f"host spstart {M} d{D}:", r)
res("sp", "host spstart accepted (setup)", r.get("ok") is True, f"{r}")
if not r.get("ok"):
    loadlock.release("mission not startable")
    finish("mission not startable")


def unpause():  # missions that open paused or with a start cutscene: like fsesscamp67
    call(a, "continue")
    if playing(a):
        call(a, "cutscene skip")
    # also when a start window (mission intro) left the game paused: a player presses play
    if (call(a, "sessiontime").get("t") or 0) < 1 or (st(a).get("timeScale") or 0) == 0:
        print("  unpause: host timecmd 3 (paused after start)"); call(a, "timecmd 3")
    call(b, "continue")
    return (st(a).get("timeScale") or 0) > 0 and (st(b).get("timeScale") or 0) > 0


# a mission that ends on a "press to continue" loading screen stays 'loading' until that click: click while waiting
# the host saves for the guest only once its session runs (time >= 1 s): missions that open paused need the
# host's unpause first, like a player clicking "continue" (else the guest waits 120-240 s for nothing)
def _host_runs():
    call(a, "continue")
    if playing(a): call(a, "cutscene skip")
    if (call(a, "sessiontime").get("t") or 0) < 1: call(a, "timecmd 3")
    return (call(a, "sessiontime").get("t") or 0) >= 1
t0 = time.time()
hw = until(lambda: st(a).get("scene") in ("GameWorld", "GameWorldLoader") and _host_runs(), 480, 3)  # the click screen is 'GameWorldLoader' 
print(f"  host session runs: {bool(hw)} after {time.time() - t0:.0f} s | t", call(a, "sessiontime"))
gj = m.wait("B", r"join: loading the host's save|campflow: guest", 240)
ig = both_in_game(a, b, 60) or (hw and until(unpause, 120, 3) and both_in_game(a, b, 60))
loadlock.release("both in the mission" if ig else "mission start failed")
ma, mb = call(a, "missionid").get("id"), call(b, "missionid").get("id")
res("sp", "both in the special mission", bool(ig) and str(ma) == str(M) and str(mb) == str(M), f"A {st(a)} B {st(b)} mission {ma}/{mb} | " + " | ".join((gj or [])[:1]))
if not ig:
    alive()
    finish("not in the game, later stages skipped")
time.sleep(8)
alive()

# ------------------------------------------------------------------ anim (diag, not in ALL): do animals move while paused?
if "anim" in STAGES:
    def animals(d):
        g = sync_check.groups(call(d, "census"))
        return {k: v for k, v in g.items() if k[0] == "animal"}
    def mv(u, v):  # nearest-position movement per animal type between two censuses
        out = []
        for k in u:
            for dd, *_ in sync_check.match(u[k], v.get(k, []))[0]:
                out.append(dd)
        return sorted(out)
    call(a, "timecmd 2"); time.sleep(3)
    for rnd in range(3):
        ha = animals(a); time.sleep(3); hb = animals(a)
        ga = animals(b); time.sleep(3); gb = animals(b)
        mh, mg = mv(ha, hb), mv(ga, gb)
        print(f"anim round {rnd}: host n {len(mh)} moved>0.01 {sum(1 for d in mh if d > 0.01)} max {max(mh or [0]):.3f} | "
              f"guest n {len(mg)} moved>0.01 {sum(1 for d in mg if d > 0.01)} max {max(mg or [0]):.3f} | ts {call(a, 'timeinfo').get('ts')}")
        okc, ln, _ = sync_check.check(a, b, f"anim {rnd}", exact=True)
        print("  ", ln.splitlines()[0] if ln else "")
    res("sp", "anim diag (info)", None, "see anim rounds")
    call(a, "timecmd 3"); time.sleep(2)

# ------------------------------------------------------------------ equality (paused, like mission67 paused_check)
if "eq" in STAGES:
    call(a, "timecmd 2"); time.sleep(3)
    try:
        okc, ln, ca = sync_check.check(a, b, f"special {M}", exact=True)
    except Exception as e:  # noqa: BLE001
        okc, ln, ca = False, f"error {type(e).__name__}: {e}", {}
    print(ln)
    if not okc:  # diag: the host slots and the guest track while still paused (z15j)
        try:
            import math as _m2
            for _o in (347,):
                ha, gb = call(a, f"utrack {_o} 400"), call(b, f"utrack {_o} 400")
                hs = {u["id"]: u for u in ha.get("host", [])}; gs = {u["id"]: u for u in gb.get("units", [])}
                print(f"  eqfail track {_o}: host ts {call(a, 'timeinfo')} guest ts {call(b, 'timeinfo')} | guest clock {gb.get('clock')} newest {gb.get('hostNewest')} delay {gb.get('delay')}")
                n = 0
                for k, h in hs.items():
                    g = gs.get(k)
                    if g is None: continue
                    hp = [float(x) for x in h["pos"].split(",")]; gp = [float(x) for x in g["lt"].split(",")]
                    dd = _m2.dist((hp[0], hp[2]), (gp[0], gp[2]))
                    if dd > 0.01 and n < 4: n += 1; print(f"   {k} d {dd:.4f} HOST {h} | GUEST {g}")
        except Exception as e:  # noqa: BLE001
            print("  eqfail track error", e)
    res("sp", "units equal (paused)", okc, ln.splitlines()[0] if ln else "")
    ea, _ = economy(a)
    eb, _ = economy(b)
    diff = {k: (ea.get(k), eb.get(k)) for k in sorted(set(ea) | set(eb)) if ea.get(k) != eb.get(k)}
    res("sp", "economy equal", not diff, f"{diff}" if diff else f"{len(ea)} types")
    call(a, "timecmd 3"); time.sleep(2)

# ------------------------------------------------------------------ track (diag, not in ALL): host slot vs guest track per unit
if "track" in STAGES:
    import math as _m
    def _v(t): return [float(x) for x in t.split(",")]
    def _d(p, q): return _m.dist((p[0], p[2]), (q[0], q[2]))
    for tobj in (TRACK_OBJ if "TRACK_OBJ" in globals() else (347,)):
        for rnd, pause in enumerate((False, True, True)):
            call(a, "timecmd 2" if pause else "timecmd 3"); time.sleep(3 if pause else 1)
            ha, gb = call(a, f"utrack {tobj} 400"), call(b, f"utrack {tobj} 400")
            hs = {u["id"]: u for u in ha.get("host", [])}
            gs = {u["id"]: u for u in gb.get("units", [])}
            bad = []
            for k, h in hs.items():
                g = gs.get(k)
                if g is None: continue
                dd = _d(_v(h["pos"]), _v(g["lt"]))
                if dd > 0.01: bad.append((dd, k, h, g))
            bad.sort(key=lambda x: -x[0])
            print(f"track obj {tobj} round {rnd} paused {pause}: host n {len(hs)} guest n {len(gs)} common {len(set(hs) & set(gs))} "
                  f"off>0.01 {len(bad)} | guest clock {gb.get('clock')} newest {gb.get('hostNewest')} delay {gb.get('delay')}")
            for dd, k, h, g in bad[:6]:
                print(f"   {k} d {dd:.4f} HOST {h} | GUEST {g}")
            onlyh = [k for k in hs if k not in gs][:5]
            if onlyh: print("   only on host:", onlyh, "| only on guest:", [k for k in gs if k not in hs][:5])
    res("sp", "track diag (info)", None, "see track rounds")
    call(a, "timecmd 3"); time.sleep(2)

# ------------------------------------------------------------------ pause and speed by both (z15h rules)
if "time" in STAGES:
    ts = lambda d: call(d, "timeinfo").get("ts")
    call(a, "timecmd 3"); time.sleep(2)
    print(f"  uistate at time stage: host {call(a, 'uistate')} | guest {call(b, 'uistate')}")
    # a mission panel still open from the start blocks the game's own speed keys (UIInputHandler: no time actions
    # while mainMenu/research/mission/sandboxWave is open; same in single player), so close it like a player would
    for nm, d in (("host", a), ("guest", b)):
        if call(d, "mpanel").get("flag"):
            print(f"  {nm} mission panel open at time stage: closing it", call(d, "mpanel toggle")); time.sleep(1.5)
    for who, d, tc, what, run in (("guest", b, 2, "pause", False), ("guest", b, 5, "speed 3", True),
                                  ("host", a, 2, "pause", False), ("host", a, 3, "speed 1", True)):
        mk = Mark()
        call(d, f"act GameTimeControl {tc}"); time.sleep(2.5)
        ra, rb, ta, tb = runs(a), runs(b), ts(a), ts(b)
        okt = ra == run and rb == run and (not run or (ta is not None and ta == tb))
        if not okt:  # diag: did the action reach the input handler, and what did the mod log right after it?
            cp = "B" if who == "guest" else "A"
            print(f"  tdiag {who} tc{tc}: act logged {bool(mk.since(cp, r'test: player action GameTimeControl'))}; "
                  f"timeinfo host {call(a, 'timeinfo')} guest {call(b, 'timeinfo')}")
            print(f"  tdiag uistate host {call(a, 'uistate')} | guest {call(b, 'uistate')}")
            for c2 in ("A", "B"):
                for ln in mk.since(c2, r"timelog|GameTimeControl|time|speed|pause|cmd")[:12]:
                    print(f"    {c2}: {ln[:230]}")
        res("sp", f"{who} {what} -> both {'run' if run else 'paused'}, same speed", okt, f"host {ra} ts {ta} | guest {rb} ts {tb}")
    call(a, "timecmd 3"); time.sleep(1)
    alive()

# ------------------------------------------------------------------ save (guest save goes to the host) and load
if "save" in STAGES:
    for d in (a, b):
        if TEST_SAVE in save_names(d):
            call(d, f"sessdelsave {TEST_SAVE}")
    until(lambda: TEST_SAVE not in save_names(a) and TEST_SAVE not in save_names(b), 20, 1)
    m0 = Mark()
    print("B sesssave:", call(b, f"sesssave {TEST_SAVE}"))
    hl = m0.wait("A", rf"saving '{TEST_SAVE}' for the guest", 30)
    on_a = until(lambda: TEST_SAVE in save_names(a), 40, 2)
    time.sleep(3)
    res("sp", "guest save lands on the host", bool(hl) and bool(on_a) and TEST_SAVE not in save_names(b), f"log {bool(hl)} file {bool(on_a)}")
    res("sp", "game runs on after the save", runs(a) and runs(b))
if "load" in STAGES:
    tgt = TEST_SAVE if TEST_SAVE in save_names(a) else None
    if not tgt:
        res("sp", "load", None, "no test save")
    else:
        m0 = Mark()
        loadlock.acquire("save load")
        print(f"A load {tgt}:", call(a, f"load {tgt}"))
        ok = both_in_game(a, b, 300)
        # some challenge maps open the loaded save with the start cutscene / paused session: the host only sends its
        # save to the guest once its session runs (Join.cs inGame needs session time), as a player would by continuing
        time.sleep(5)
        print(f"  after load: host cutscene {playing(a)} sessiontime {call(a, 'sessiontime')} uistate {call(a, 'uistate')}")
        gd = m0.wait("B", r"join: loaded, continuing|join: loading the host.s save", 20)
        if not gd:
            print("  guest has no save yet: continuing on the host like a player:", until(unpause, 90, 3))
            gd = m0.wait("B", r"join: loaded, continuing|join: loading the host.s save", 120)
        ok = (both_in_game(a, b, 300) or (until(unpause, 90, 3) and both_in_game(a, b, 30))) and ok
        loadlock.release("save loaded")
        ma, mb = call(a, "missionid").get("id"), call(b, "missionid").get("id")
        time.sleep(8)
        na, nb = census_n(a), census_n(b)
        res("sp", "load: both back in the same special mission", ok and bool(gd) and str(ma) == str(M) and str(mb) == str(M), f"ok {ok} gd {bool(gd)} mission {ma}/{mb} A {st(a)} B {st(b)}")
        res("sp", "load: same unit count", na > 0 and abs(na - nb) <= max(3, 0.05 * max(na, nb)), f"host {na} guest {nb}")
    alive()

# ------------------------------------------------------------------ defeat on both, then win on both
wl = lambda d: call(d, "winlose")
if "lose" in STAGES:
    call(a, "timecmd 3"); time.sleep(2)
    print("endmission lose:", call(a, "endmission lose"))
    ho = until(lambda: wl(a).get("open"), 30, 1)
    go = until(lambda: wl(b).get("open"), 30, 1)
    res("sp", "defeat screen on host and guest", bool(ho) and bool(go), f"host {wl(a)} guest {wl(b)}")
    if ho and go:
        time.sleep(4)
        loadlock.acquire("restart after defeat")
        mh = Mark()
        print("host click:", call(a, "screenclick"))
        mh.wait("B", r"host is loading another save|join: loading the host's save|host loads", 120)
        rg = both_in_game(a, b, 300) or (until(unpause, 120, 3) and both_in_game(a, b, 30))
        loadlock.release("restart done")
        res("sp", "host restart after defeat: both back in the mission", bool(rg), f"A {st(a)} B {st(b)} mission {call(a, 'missionid').get('id')}/{call(b, 'missionid').get('id')}")
        if not rg:
            alive()
            finish()
    alive()
if "win" in STAGES:
    pa0, pb0 = call(a, "sessprofile"), call(b, "sessprofile")
    call(a, "timecmd 3"); time.sleep(2)
    m = Mark()
    print("endmission win:", call(a, "endmission win"))
    ho = until(lambda: wl(a).get("open"), 30, 1)
    go = until(lambda: wl(b).get("open"), 30, 1)
    res("sp", "win screen on host and guest", bool(ho) and bool(go), f"host {wl(a)} guest {wl(b)}")
    time.sleep(4)
    print("host click:", call(a, "screenclick"))
    end = time.time() + 120
    while time.time() < end:
        if playing(a):
            call(a, "cutscene skip")
        if st(a).get("scene") == "MainMenu" or (not wl(a).get("open") and not playing(a)):
            break
        time.sleep(3)
    if wl(a).get("open"):
        print("host second click:", call(a, "screenclick"))
    gb = until(lambda: st(b).get("scene") == "MainMenu" or not wl(b).get("open"), 60, 2)
    res("sp", "guest follows the host off the win screen", bool(gb), f"A {st(a).get('scene')} B {st(b).get('scene')}")
    time.sleep(8)
    pa1, pb1 = call(a, "sessprofile"), call(b, "sessprofile")
    print("profiles host", pa0, "->", pa1, "guest", pb0, "->", pb1)
    res("sp", "profiles after the win (info: special missions may not be stored as progress)", None,
        f"host {pa0.get('missions')}|{pa0.get('links')} -> {pa1.get('missions')}|{pa1.get('links')}; "
        f"guest {pb0.get('missions')}|{pb0.get('links')} -> {pb1.get('missions')}|{pb1.get('links')}")
    alive()

print("A", ss(a).get("scene"), "B", ss(b).get("scene"))
alive()
finish()
