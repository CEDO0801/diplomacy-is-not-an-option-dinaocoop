"""0.4.1 feature table, group UNITS (rows 49-53, 71, 77, 78, 81, 83-85, 87, 105). Pair test: host A + guest B (local TCP, pair67.start).
Usage: funits67.py <save> [stages]   default save "City of Joy, mission start"
stages (comma list, default all, in this order):
  shift      #49 shift + click in the barracks trains 5, also on the guest (host control, plain click negative)
  squad      #50 control groups stay local (guest group recalls its units, host knows nothing of it)
  sel        #51 selection handoff both ways (+ mutation: selhand off keeps both selections)
  formation  #52 the other side sees the formation circles while dragging, #53 preview rate (+ mutation fvfast off)
  hp         #71 health bars on the guest
  flag       #77 guest rally flag reaches the host, no flag flashes on the host (+ positive control)
  warn       #78 "not enough resources" on the guest (rich negative, + mutation trainwarn off)
  research   #81 guest cancels a research
  ray        #83 guest astral ray follows the mouse, right click ends it at once, second click fixes it; #84 spell effects
  fx         #84 green mist / loot / flying trees mirrored
  tomb       #85 tombstones mirrored (cemetery + gravediggers by the host)
  tower      #87 guest soldiers onto the castle, move-out button stays local, guest moves them out
  fog        #105 enemies brought next to the town become visible on the guest (far one stays hidden)
Output: one line per check "[#<row> <name>] PASS|FAIL|INFO <details>", at the end "==== N pass / M fail".
Uses the TestApi group commands "u*" (TestApiUnits.cs) plus the shared ones (cmd ... late, act, ground, tag, find, queue,
research, feature, uicursor) and bld* reads from TestApiBuild.cs. Test copies only (ports 47811/47812, logs under
D:/coop-test/dinao-u67/A|B). Player inputs go the player's way (act = key/button, cmd late = the command a click makes,
ushift/udrag = the shift click and the right-button drag right after the UI input handler); results are read from game
and mod state. No real world click exists in the test API: the tower move-out ground click is made as the command it
produces (cmd UnitOutTowerCommand late), said in its line."""
import math
import re
import sys
import time

from pair67 import call, start

SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"
ALL = "shift,squad,sel,formation,simul,hp,flag,warn,research,ray,fx,tomb,tower,fog"
STAGES = [s for s in (sys.argv[2] if len(sys.argv) > 2 and sys.argv[2] not in ("", "x", "all") else ALL).split(",") if s]
LOGS = {"A": "D:/coop-test/dinao-u67/A-rel/BepInEx/dinao_coop.log", "B": "D:/coop-test/dinao-u67/B-rel/BepInEx/dinao_coop.log"}
HOUSE, BARRACKS, OBELISK, CEMETERY, GRAVEDIGGER = 91, 113, 99, 78, 95
UNIT = 66          # the unit the barracks trains in accept67 (UnitTrainCommand param 66)
TRAIN_ACT = 71     # PlayerActionType of the train button (0.3.x test_trainwarn); the answer's name is checked
RAY, METEOR = 6, 1  # SpellType: 6 = astral ray (DeathRay), 1 = meteorite
results = []
TOGGLED = []       # (side, feature) switched off by a mutation check: switched on again in finally


def res(row, name, ok, info=""):
    results.append((row, name, ok))
    word = "PASS" if ok is True else "FAIL" if ok is False else "INFO"
    print(f"[#{row} {name}] {word} {info}".rstrip(), flush=True)


class Dead(Exception):
    pass


def c(d, cmd):
    """call() that ends the run when a copy is gone (dead copy = FAIL, no hang: the driver socket has a 40 s timeout)."""
    r = call(d, cmd)
    if r.get("dead"):
        raise Dead(f"{'host A' if d is a else 'guest B'} not answering on '{cmd}': {r.get('error')}")
    return r


# ---------------------------------------------------------------- logs (read from a byte offset, never the whole run)

def mark(side):
    try:
        with open(LOGS[side], "rb") as f:
            f.seek(0, 2)
            return f.tell()
    except OSError:
        return 0


def since(side, m, pat):
    try:
        with open(LOGS[side], "rb") as f:
            f.seek(m)
            txt = f.read().decode("utf-8", errors="replace")
    except OSError:
        return []
    return [l.strip()[19:260] for l in txt.splitlines() if re.search(pat, l)]


def wait_log(side, m, pat, timeout):
    end = time.time() + timeout
    while True:
        hit = since(side, m, pat)
        if hit or time.time() >= end:
            return hit
        time.sleep(0.25)


def wait_until(fn, timeout, every=0.3):
    end = time.time() + timeout
    while True:
        v = fn()
        if v or time.time() >= end:
            return v
        time.sleep(every)


# ---------------------------------------------------------------- game helpers

def ids(d, typ, obj=None, n=3000):
    q = f"find {typ} {n}" + (f" obj {obj}" if obj is not None else "") + " not CurrentBuildingForConstruction"
    r = c(d, q)
    return set(r.get("ids", "").split()) if r.get("ok") else set()


def pos(d, e):
    r = c(d, f"pos {e}")
    return (float(r["x"]), float(r["z"])) if r.get("ok") else None


def dist(p, q):
    return math.hypot(p[0] - q[0], p[1] - q[1]) if p and q else 1e9


def guest_ids(hids):
    """Host ids -> the guest's entities ("null" where the guest has none)."""
    hids = list(hids)
    return list(c(b, "uwire in " + " ".join(hids)).get("ids", [])) if hids else []


def host_ids(gids):
    gids = list(gids)
    return list(c(b, "uwire out " + " ".join(gids)).get("ids", [])) if gids else []


def selected(d):
    return set(c(d, "usel").get("ids", []))


def unselect_all(d):
    for i in c(d, "find Selected 200").get("ids", "").split():
        c(d, f"tag {i} - Selected")


def select_ids(d, lst, clear=True):
    if clear:
        unselect_all(d)
    for i in lst:
        c(d, f"tag {i} + Selected")
    time.sleep(0.8)


def army(d, n=60):
    return c(d, f"uarmy {n}").get("units", [])


def qcount(d, e):
    r = c(d, f"queue {e}")
    return r.get("count", 0) if r.get("ok") else 0


def feature(d, name, on):
    r = c(d, f"feature {name} {'on' if on else 'off'}")
    key = (d is a, name)
    if not on and key not in TOGGLED:
        TOGGLED.append(key)
    if on and key in TOGGLED:
        TOGGLED.remove(key)
    return r


def flag_point(e):
    """A trainer's flag point on the host: the building record (bldone fx fz), else the raw UnitTrainer field."""
    r = c(a, f"bldone {e}")
    if r.get("ok") and r.get("b"):
        return float(r["b"]["fx"]), float(r["b"]["fz"])
    raw = c(a, f"trainer {e}").get("flagRaw", "")
    parts = raw.split(",")
    try:
        if len(parts) == 2:
            return float(parts[0]), float(parts[1])
        if len(parts) == 4:   # decimal commas
            return float(parts[0] + "." + parts[1]), float(parts[2] + "." + parts[3])
    except ValueError:
        pass
    return None


def fast_until_built(limit=150):
    c(a, "timecmd 5")
    t = time.time()
    while time.time() - t < limit:
        time.sleep(3)
        if c(a, "find InConstruction 5").get("count", 1) == 0:
            break
    c(a, "timecmd 3")
    time.sleep(3)
    return c(a, "find InConstruction 5").get("count")


def leave_build_mode(d):
    for _ in range(2):
        c(d, "cmd ConstructionCancelCommand late")
        time.sleep(0.4)
    c(d, "ground off")


def point(d, x, z):
    c(d, f"ground {x:.2f} {z:.2f}")
    if d is a:
        c(d, f"cmd ConstructionMoveCommand pos {x:.2f} {z:.2f} late")
    time.sleep(0.5)
    return c(d, "buildinfo")


def select_build(d, obj):
    c(d, f"cmd ConstructionSelectCommand param {obj}")
    time.sleep(0.8)


def spots(cx, cz):
    for r in (16, 22, 28, 34, 40, 46):
        for k in range(8):
            ang = k * math.pi / 4 + r * 0.1
            yield round(cx + r * math.cos(ang), 1), round(cz + r * math.sin(ang), 1)


def place(d, obj, cx, cz, tries=30):
    """d builds obj at the first spot its game allows. Returns the host's new ids."""
    before = ids(a, "BuildingBase", obj)
    select_build(d, obj)
    for i, (x, z) in enumerate(spots(cx, cz)):
        if i >= tries:
            break
        bi = point(d, x, z)
        if bi.get("obj") != obj:
            select_build(d, obj)
            bi = point(d, x, z)
        if bi.get("allowed") != "True":
            continue
        c(d, "cmd ConstructionBuildCommand late")
        new = wait_until(lambda: ids(a, "BuildingBase", obj) - before, 6, 0.5)
        if new:
            leave_build_mode(d)
            return new
    leave_build_mode(d)
    return set()


BAR = {}


def barracks():
    """A finished barracks on the host and its guest copy (existing one first, else the guest builds one)."""
    if BAR.get("ha"):
        return BAR["ha"], BAR["hb"]
    building = ids(a, "InConstruction")
    have = sorted(ids(a, "BuildingBase", BARRACKS) - building)
    if not have:
        new = place(b, BARRACKS, CX, CZ)
        print(f"guest barracks: host new {sorted(new)}", flush=True)
        if not new:
            return None, None
        fast_until_built()
        have = sorted(new)
    ha = have[0]
    hb = guest_ids([ha])[0]
    if hb == "null":
        return ha, None
    BAR.update(ha=ha, hb=hb)
    return ha, hb


def ensure_army(n=6):
    """At least n own units on the guest, trained in the barracks. No prefab spawn: 'spawn 66' crashes the host in the
    6.7 beta (units1/2/4: ArmyTrainingSystem 'Non type of Unit trainer', then a Burst abort)."""
    if c(b, "uarmy 1").get("count", 0) >= n:
        return True
    ha, hb = barracks()
    for rnd in range(3 if ha else 0):  # units15: one round gave 11 of 12 (queue empty, 16 idle): train in rounds
        have = c(b, "uarmy 1").get("count", 0)
        if have >= n:
            break
        select_ids(a, [ha])
        for _ in range(n - have + 1):
            c(a, f"cmd UnitTrainCommand param {UNIT} late")
            time.sleep(0.3)
        c(a, f"tag {ha} - Selected")
        c(a, "timecmd 5")
        wait_until(lambda: c(b, "uarmy 1").get("count", 0) >= n, 150, 3)
        c(a, "timecmd 3")
    ok = c(b, "uarmy 1").get("count", 0) >= n
    if not ok:
        bx = BAR.get("ha")
        print(f"army: too few: host uarmy {c(a, 'uarmy 1').get('count')} guest uarmy {c(b, 'uarmy 1').get('count')}, "
              f"host queue {qcount(a, ha) if ha else None}, common {c(a, 'ucommon')}, "
              f"near barracks host {c(a, f'unear {CX:.1f} {CZ:.1f} 40 units').get('hist') if bx else None}", flush=True)
    return ok


# ---------------------------------------------------------------- stages

def stage_shift():
    ha, hb = barracks()
    if not (ha and hb):
        res(49, "barracks on both", False, f"host {ha} guest {hb}")
        return
    unemp = c(a, "ucommon").get("unemp", -1)
    unselect_all(a)
    select_ids(b, [hb])
    q0 = qcount(a, ha)
    r = c(b, f"ushift {UNIT} noshift")
    wait_until(lambda: qcount(a, ha) != q0, 4)
    time.sleep(1.0)
    q1 = qcount(a, ha)
    res(49, "guest plain click trains 1 (negative)", q1 - q0 == 1, f"host queue {q0} -> {q1} ({r.get('type')})")
    c(b, f"ushift {UNIT}")
    wait_until(lambda: qcount(a, ha) != q1, 4)
    time.sleep(1.5)
    q2 = qcount(a, ha)
    g = q2 - q1
    res(49, "guest shift click trains several", g > 1, f"host queue {q1} -> {q2}, unemployed {unemp}")
    if g == 5:
        res(49, "guest shift click trains 5", True, "")
    else:
        res(49, "guest shift click trains 5", False if unemp >= 6 else None,
            f"+{g} with {unemp} unemployed" + ("" if unemp >= 6 else " (too few unemployed to expect 5: not a proof)"))
    same = wait_until(lambda: qcount(b, hb) == qcount(a, ha), 5)
    res(49, "guest queue equals host queue", bool(same), f"host {qcount(a, ha)} guest {qcount(b, hb)}")
    c(b, f"tag {hb} - Selected")
    # host control (the same test input on the game's own side): proves ushift is a shift click
    c(a, "timecmd 5")
    wait_until(lambda: qcount(a, ha) == 0, 120, 3)
    c(a, "timecmd 3")
    select_ids(a, [ha])
    c(a, "selupd")  # like a real click: the game recomputes the selected trainers (else trainer type Non)
    time.sleep(0.6)
    h0 = qcount(a, ha)
    c(a, f"ushift {UNIT} hold")  # Shift held a moment before the click, as a player does (and as the guest path holds it)
    time.sleep(0.5)
    c(a, f"ushift {UNIT} upd")  # Shift still held while the game recomputes the selected trainers, then the command
    wait_until(lambda: qcount(a, ha) != h0, 4)
    time.sleep(1.5)
    h1 = qcount(a, ha)
    res(49, "host shift click trains several (control)", h1 - h0 > 1, f"host queue {h0} -> {h1}")
    c(a, f"tag {ha} - Selected")
    c(a, "timecmd 5")
    wait_until(lambda: qcount(a, ha) == 0, 120, 3)
    c(a, "timecmd 3")


def stage_cancel():
    """#76: the guest trains in its barracks copy and cancels again; the host queue follows, both queues stay equal."""
    ha, hb = barracks()
    if not ha or not hb:
        res(76, "barracks on both", False, f"host {ha} guest {hb}")
        return
    unselect_all(a)
    select_ids(b, [hb])
    q0 = qcount(a, ha)
    for _ in range(2):
        c(b, f"ushift {UNIT} noshift")
        time.sleep(0.6)
    wait_until(lambda: qcount(a, ha) >= q0 + 2, 5)
    q1 = qcount(a, ha)
    res(76, "guest trains 2 (host queue)", q1 - q0 == 2, f"host queue {q0} -> {q1}")
    same1 = wait_until(lambda: qcount(b, hb) == qcount(a, ha), 5)
    res(76, "queues equal after training", bool(same1), f"host {qcount(a, ha)} guest {qcount(b, hb)}")
    used = None
    for par in (UNIT, 0, 1):
        c(b, f"cmd UnitTrainCancelCommand param {par} late")
        if wait_until(lambda: qcount(a, ha) < q1, 4):
            used = par
            break
    q2 = qcount(a, ha)
    res(76, "guest cancel shrinks the host queue", q2 < q1, f"host queue {q1} -> {q2}, cancel param {used}")
    same2 = wait_until(lambda: qcount(b, hb) == qcount(a, ha), 5)
    res(76, "queues equal after cancel", bool(same2), f"host {qcount(a, ha)} guest {qcount(b, hb)}")
    c(b, f"tag {hb} - Selected")


def stage_squad():
    if not ensure_army(4):
        res(50, "guest army", False, f"guest units {c(b, 'uarmy 1').get('count')}")
        return
    gu = [u["id"] for u in army(b, 40)][:4]
    hu = host_ids(gu)
    unselect_all(a)
    hq0 = c(a, "usquad")
    mA = mark("A")
    select_ids(b, gu)
    r = c(b, "cmd SquadCreateCommand param 1 late")
    time.sleep(1.5)
    gq = c(b, "usquad")
    unselect_all(b)
    time.sleep(0.8)
    c(b, "cmd SelectSquadCommand param 1 late")
    back = wait_until(lambda: set(gu) <= selected(b), 4)
    res(50, "guest control group recalls its units", bool(back),
        f"{r.get('type') or r.get('error')}; group of {len(gu)}, selected now {len(selected(b))}; guest markers {gq.get('count')}")
    host_cmd = since("A", mA, r"SquadCreateCommand|SelectSquadCommand")
    res(50, "guest group command stays local (no host command)", not host_cmd, f"host log {host_cmd[-1:]}")
    hq1 = c(a, "usquad")
    res(50, "host has no new group (negative)", hq1.get("count") == hq0.get("count"), f"host markers {hq0.get('count')} -> {hq1.get('count')}")
    c(a, "cmd SelectSquadCommand param 1 late")
    time.sleep(1.5)
    leak = set(hu) & selected(a)
    res(50, "host's own group key does not pick the guest's group (negative)", not leak, f"host selected {len(selected(a))}, of the guest's group {len(leak)}")
    unselect_all(a)
    unselect_all(b)


def stage_sel():
    if not ensure_army(6):
        res(51, "army", False, "too few units")
        return
    hu = [u["id"] for u in army(a, 40)][:3]
    gu = guest_ids(hu)
    if "null" in gu or not gu:
        res(51, "guest copies of 3 host units", False, f"host {hu} guest {gu}")
        return
    unselect_all(a)
    unselect_all(b)
    select_ids(a, hu, clear=False)
    s0 = c(a, "usel").get("sent", 0)
    hs = selected(a)
    mA = mark("A")
    select_ids(b, gu, clear=False)
    let_go = wait_until(lambda: not (set(hu) & selected(a)), 5, 0.2)
    res(51, "guest takes host units: host lets go", bool(let_go) and set(gu) <= selected(b),
        f"host had {len(set(hu) & hs)}/3, now {len(set(hu) & selected(a))}; guest keeps {len(set(gu) & selected(b))}; host '{since('A', mA, 'partner took')[-1:]}'")
    select_ids(a, hu, clear=False)
    back = wait_until(lambda: not (set(gu) & selected(b)), 5, 0.2)
    res(51, "host takes them back: guest lets go", bool(back) and set(hu) <= selected(a),
        f"guest now {len(set(gu) & selected(b))}, host {len(set(hu) & selected(a))}, host sent {s0} -> {c(a, 'usel').get('sent')}")
    # mutation: without the handoff both keep the same units (the check above can fail)
    feature(a, "selhand", False)
    feature(b, "selhand", False)
    try:
        select_ids(b, gu, clear=False)
        time.sleep(3)
        both = set(hu) <= selected(a) and set(gu) <= selected(b)
        res(51, "mutation selhand off: both keep the units", both, f"host {len(set(hu) & selected(a))} guest {len(set(gu) & selected(b))}")
    finally:
        feature(a, "selhand", True)
        feature(b, "selhand", True)
    unselect_all(a)
    unselect_all(b)


NEAR0 = [0, 0]  # max views near 0,0 during the drags (host, guest)


def fv_window(drag_side, sx, sz, ex, ez, frames=150):
    """One drag on drag_side; polls ufv on both. Returns (host max, guest max, drag state)."""
    hmax = gmax = 0
    c(drag_side, f"udrag start {sx:.1f} {sz:.1f} {ex:.1f} {ez:.1f} frames {frames}")
    t0 = time.time()
    raw = False
    while time.time() - t0 < frames / 30.0 + 2:
        if not raw and time.time() - t0 > 1.5:
            raw = True  # 0.4.1: how the 6.7 pool looks mid-drag (PostTransformMatrix hides it)
            print(f"    ufv raw mid-drag host {str(c(a, 'ufv raw'))[:600]}", flush=True)
            print(f"    ufv raw mid-drag guest {str(c(b, 'ufv raw'))[:600]}", flush=True)
        fa, fb = c(a, "ufv"), c(b, "ufv")
        hmax = max(hmax, fa.get("visible", 0))
        gmax = max(gmax, fb.get("visible", 0))
        NEAR0[0] = max(NEAR0[0], fa.get("near0", 0))
        NEAR0[1] = max(NEAR0[1], fb.get("near0", 0))
        if not c(drag_side, "udrag state").get("on"):
            break
        time.sleep(0.1)
    c(drag_side, "udrag stop")
    st = wait_until(lambda: (lambda s: s if not s.get("on") else None)(c(drag_side, "udrag state")), 15, 0.3) or c(drag_side, "udrag state")
    return hmax, gmax, st


def rate_line(m):
    hit = wait_log("B", m, r"formation preview: \d+ changes in [\d.,]+ s \(\d+/s\)", 5)
    if not hit:
        return None, None
    mm = re.search(r"\((\d+)/s active", hit[-1]) or re.search(r"\((\d+)/s\)", hit[-1])  # 0.4.1: active rate (no still tail)
    return (int(mm.group(1)) if mm else None), hit[-1]


def max_gap(line):
    mm = re.search(r"max gap (\d+) ms", line or "")
    return int(mm.group(1)) if mm else None


def no_leftovers(when):
    """Orchestrator 2026-12-15: after a drag the guest shows 0 views (not the 200 of 0.4.0) and none sits near 0,0."""
    ok = wait_until(lambda: c(b, "ufv").get("visible", 1) == 0 and c(b, "ufv").get("near0", 1) == 0, 4)
    g, h = c(b, "ufv"), c(a, "ufv")
    res(52, f"no circles left on the guest {when}", bool(ok),
        f"guest visible {g.get('visible')} near0 {g.get('near0')} unused {g.get('unused')} all {g.get('all')} pool {g.get('pool')}; host visible {h.get('visible')} near0 {h.get('near0')}")


def stage_formation():
    if not ensure_army(6):
        res(52, "army", False, "too few units")
        return
    gu = [u["id"] for u in army(b, 40)][:6]
    p = [(u["x"], u["z"]) for u in army(b, 40)][:6]
    mx, mz = sum(q[0] for q in p) / len(p), sum(q[1] for q in p) / len(p)
    unselect_all(a)
    select_ids(b, gu)
    base = (c(a, "ufv").get("visible", 0), c(b, "ufv").get("visible", 0))
    mB = mark("B")
    print("    ucs on host before guest drag", c(a, "ucs on reset"), flush=True)
    hmax, gmax, st = fv_window(b, mx + 14, mz, mx + 14, mz + 10)
    print("    ucs on host after guest drag", c(a, "ucs"), flush=True)
    # 0.4.1 units11: a guest unit command (to tower) was applied on the host and did nothing; does the drag's final
    # move order make the guest's units walk at all?
    tgt = (mx + 14, mz)
    d0 = [dist(pos(b, u), tgt) for u in gu]
    hu = host_ids(gu)
    for k in range(3):
        print(f"    uq host t{k*2} {str(c(a, 'uq ' + ' '.join(hu)))[:900]}", flush=True)
        if k == 0:
            print(f"    uq guest t0 {str(c(b, 'uq ' + ' '.join(gu)))[:500]}", flush=True)
        time.sleep(2)
    d1 = [dist(pos(b, u), tgt) for u in gu]
    print(f"    guest drag target {tgt[0]:.1f} {tgt[1]:.1f}, guest units now {[pos(b, u) for u in gu]}", flush=True)
    walked = sum(1 for x, y in zip(d0, d1) if x < 1e8 and y < x - 2)
    res(52, "guest drag order: the guest's units walk to the target", walked >= 3, f"{walked}/{len(gu)} closer by > 2 m; before {[round(x, 1) for x in d0]} after {[round(x, 1) for x in d1]}")
    res(52, "guest drag: host shows the circles", hmax > base[0], f"host visible max {hmax} (before {base[0]}); drag {st.get('made')} cmds, errors {st.get('errors')} {st.get('lastErr')}")
    res(52, "guest drag: guest sees the circles", gmax > base[1], f"guest visible max {gmax} (before {base[1]})")
    gone = wait_until(lambda: c(a, "ufv").get("visible", 0) <= base[0] and c(b, "ufv").get("visible", 0) <= base[1], 4)
    res(52, "circles gone after the drag", bool(gone), f"host {c(a, 'ufv').get('visible')} guest {c(b, 'ufv').get('visible')}")
    no_leftovers("after the guest drag")
    fast, line = rate_line(mB)
    unselect_all(b)
    # host drag: the guest sees the host's circles
    hu = [u["id"] for u in army(a, 40)][:6]
    select_ids(a, hu)
    time.sleep(0.5)
    c(a, "ucs on reset")
    hmax2, gmax2, st2 = fv_window(a, mx - 14, mz, mx - 14, mz - 10)
    print("    ucs on host after host drag", c(a, "ucs"), flush=True)
    res(52, "host drag: guest sees the circles", gmax2 > base[1] and hmax2 > base[0], f"host max {hmax2} guest max {gmax2}; drag {st2.get('made')} cmds")
    no_leftovers("after the host drag")
    unselect_all(a)
    # #53 rate: fvfast on (above) against a mutation run with fvfast off on the host
    select_ids(b, gu)
    feature(a, "fvfast", False)
    try:
        m2 = mark("B")
        fv_window(b, mx + 14, mz - 8, mx + 14, mz + 2)
        slow, line2 = rate_line(m2)
    finally:
        feature(a, "fvfast", True)
    unselect_all(b)
    gap = max_gap(line)
    ok = fast is not None and fast >= 15 and (slow is None or fast > slow * 1.4) and (gap is None or gap <= 150)
    res(53, "formation preview without stutter", ok, f"fvfast on: {line or 'no rate line'}; fvfast off: {line2 or 'no rate line'}")
    res(52, "no circles near 0,0 during the drags", NEAR0 == [0, 0], f"max near0 host {NEAR0[0]} guest {NEAR0[1]}")
    res(53, "mutation fvfast off is slower", None if slow is None or fast is None else slow <= 11 and fast > slow, f"{fast}/s against {slow}/s")


def stage_simul():
    """0.4.1 (orchestrator 2026-12-15): the guest's selection is kept until SimLast of the next frame. Host and guest
    order a move at the same moment: each group walks to its own target, the other group does not follow it, and
    the host's selection is unchanged afterwards."""
    if not ensure_army(10):  # units15/16: the save tops out at 11 units (queue empty), so two groups of 5
        res(117, "army", False, "too few units")
        return
    g_ids = [u["id"] for u in army(b, 40)][:5]
    g_host = [x for x in host_ids(g_ids) if x != "null"]
    h_ids = [u["id"] for u in army(a, 40) if u["id"] not in g_host][:5]
    if len(g_host) < 3 or len(h_ids) < 3:
        res(117, "two separate groups", False, f"guest {g_host} host {h_ids}")
        return
    p = [pos(a, u) for u in g_host + h_ids]
    p = [q for q in p if q]
    mx, mz = sum(q[0] for q in p) / len(p), sum(q[1] for q in p) / len(p)
    G, H = (mx + 16, mz + 6), (mx - 16, mz - 6)
    select_ids(b, g_ids)
    select_ids(a, h_ids)
    g0 = [dist(pos(a, u), G) for u in g_host]
    h0 = [dist(pos(a, u), H) for u in h_ids]
    hg0 = [dist(pos(a, u), G) for u in h_ids]
    gh0 = [dist(pos(a, u), H) for u in g_host]
    # both drags start in the same call burst (short drags: the final order comes within a second)
    c(b, f"udrag start {G[0]:.1f} {G[1]:.1f} {G[0]:.1f} {G[1] + 6:.1f} frames 20")
    c(a, f"udrag start {H[0]:.1f} {H[1]:.1f} {H[0]:.1f} {H[1] - 6:.1f} frames 20")
    wait_until(lambda: not c(a, "udrag state").get("on") and not c(b, "udrag state").get("on"), 15, 0.3)
    c(a, "udrag stop"); c(b, "udrag stop")
    time.sleep(0.5)
    hsel = selected(a)
    time.sleep(7)
    g1 = [dist(pos(a, u), G) for u in g_host]
    h1 = [dist(pos(a, u), H) for u in h_ids]
    hg1 = [dist(pos(a, u), G) for u in h_ids]
    gh1 = [dist(pos(a, u), H) for u in g_host]
    closer = lambda d0, d1: sum(1 for x, y in zip(d0, d1) if x < 1e8 and y < x - 2)
    gw, hw = closer(g0, g1), closer(h0, h1)
    hx, gx = closer(hg0, hg1), closer(gh0, gh1)
    res(117, "same moment: the guest's units walk to the guest's target", gw >= 3, f"{gw}/{len(g_host)} closer")
    res(117, "same moment: the host's units walk to the host's target", hw >= 3, f"{hw}/{len(h_ids)} closer")
    res(117, "same moment: no host unit follows the guest's order, no guest unit the host's", hx == 0 and gx == 0,
        f"host units closer to the guest target {hx}, guest units closer to the host target {gx}")
    res(117, "host selection unchanged after the guest command", hsel == set(h_ids), f"host selected {sorted(hsel)} expected {sorted(h_ids)}")
    unselect_all(a)
    unselect_all(b)


def stage_hp():
    if not ensure_army(6):
        res(71, "army", False, "too few units")
        return
    units = [u for u in army(a, 40)][:12]
    hu = [u["id"] for u in units]
    gu = guest_ids(hu)
    pairs = [(u, g) for u, g in zip(units, gu) if g != "null"]
    if not pairs:
        res(71, "guest copies", False, f"host {hu} guest {gu}")
        return
    q = " ".join(g for _, g in pairs)
    b0 = c(b, f"uhp {q}").get("units", [])
    full = [x for x in b0 if not x["dmg"] and (x["fill"] == "-" or float(x["fill"]) >= 0.99)]
    res(71, "guest copies full before (negative)", len(full) == len(b0) and len(b0) > 0, f"{len(full)}/{len(b0)} full")
    for u, _ in pairs:
        c(a, f"set {u['id']} Health currentHealth {max(1.0, u['hp'] / 2):.1f}")
    time.sleep(6)
    b1 = c(b, f"uhp {q}").get("units", [])
    hurt = [x for x in b1 if x["dmg"] and x["fill"] != "-" and float(x["fill"]) < 0.99]
    half = [x for x in hurt if 0.3 <= float(x["fill"]) <= 0.7]
    res(71, "guest shows the health bars", len(b1) > 0 and len(hurt) >= 0.8 * len(b1),
        f"{len(hurt)}/{len(b1)} hurt with a bar, {len(half)} near half; e.g. {b1[:2]}")
    ha = c(a, f"uhp {' '.join(u['id'] for u, _ in pairs)}").get("units", [])
    print(f"host bars (control): {ha[:2]}", flush=True)
    for u, _ in pairs:
        c(a, f"set {u['id']} Health currentHealth {u['hp']:.1f}")


def stage_flag():
    ha, hb = barracks()
    if not (ha and hb):
        res(77, "barracks on both", False, f"host {ha} guest {hb}")
        return
    unselect_all(a)
    unselect_all(b)
    p = pos(a, ha)
    tx, tz = p[0] + 12, p[1] + 9
    f0 = flag_point(ha)
    c(a, "uflag start")
    time.sleep(1.0)
    mA = mark("A")
    select_ids(b, [hb], clear=False)
    c(b, f"cmd UnitTrainerFlagSetCommand pos {tx:.1f} {tz:.1f} late")
    time.sleep(2.0)
    for _ in range(2):
        c(b, f"cmd UnitTrainCommand param {UNIT} late")
        time.sleep(1.5)
    time.sleep(1.5)
    st = c(a, "uflag stop")
    c(b, f"tag {hb} - Selected")
    f1 = flag_point(ha)
    log = since("A", mA, "guest rally point set on")
    res(77, "guest rally point reaches the host", dist(f1, (tx, tz)) < 1.5, f"host flag {f0} -> {f1}, target {tx:.1f} {tz:.1f}; {log[-1:] or 'no log'}")
    gp = c(b, f"bldone {hb}").get("b") or {}
    res(77, "guest's own flag point", dist((gp.get("fx", 1e9), gp.get("fz", 1e9)), (tx, tz)) < 1.5, f"guest record {gp.get('fx')} {gp.get('fz')}")
    s = st.get("stats", {}).get("UnitTrainerFlag.vis")
    flash_free = s is not None and s[1] == s[2] == s[0]
    # positive control: the host selects its barracks, its own flag shows (the measure sees a flag that appears)
    c(a, "uflag start")
    time.sleep(0.8)
    c(a, f"tag {ha} + Selected")
    c(a, "selupd")  # 0.4.1: a tag is no click; the game recomputes the selected trainers only on a selection update
    time.sleep(1.5)
    print("    flag control now", c(a, "uflag now"), flush=True)
    c(a, f"tag {ha} - Selected")
    c(a, "selupd")
    time.sleep(1.0)
    ctlall = c(a, "uflag stop")
    print("    flag control stats", ctlall.get("stats"), flush=True)
    ctl = ctlall.get("stats", {}).get("UnitTrainerFlag.vis")
    seen = ctl is not None and ctl[2] > ctl[1]
    res(77, "control: host selection shows its flag", seen, f"vis first/min/max {ctl}")
    res(77, "no flag flashes on the host", flash_free if seen else None,
        f"vis first/min/max {s} over {st.get('frames')} frames, held frames {st.get('holdFrames')}" + ("" if seen else " (control saw no flag: not a proof)"))


def stage_warn():
    ha, hb = barracks()
    if not (ha and hb):
        res(78, "barracks on both", False, f"host {ha} guest {hb}")
        return
    unselect_all(a)
    select_ids(b, [hb])
    c(a, "res 5000")
    time.sleep(3)
    w0, wa0, q0 = c(b, "uwarn"), c(a, "uwarn"), qcount(a, ha)
    r = c(b, f"act {TRAIN_ACT} {UNIT}")
    time.sleep(3)
    w1, q1 = c(b, "uwarn"), qcount(a, ha)
    res(78, "train button is the train action", "train" in str(r.get("name", "")).lower(), f"act {TRAIN_ACT} = {r.get('name')}")
    res(78, "rich: trains, no warning (negative)", w1.get("price") == w0.get("price") and q1 > q0, f"guest warnings {w0.get('price')} -> {w1.get('price')}, host queue {q0} -> {q1}")
    c(a, "res 0")
    time.sleep(4)
    w2, q2 = c(b, "uwarn"), qcount(a, ha)
    c(b, f"act {TRAIN_ACT} {UNIT}")
    time.sleep(3)
    w3, wa3, q3 = c(b, "uwarn"), c(a, "uwarn"), qcount(a, ha)
    res(78, "poor: guest shows 'not enough resources'", w3.get("price", 0) > w2.get("price", 0),
        f"guest price warnings {w2.get('price')} -> {w3.get('price')}, messages {w2.get('msg')} -> {w3.get('msg')}, last '{w3.get('last')}'")
    res(78, "poor: host trains nothing", q3 == q2, f"host queue {q2} -> {q3}")
    res(78, "host shows no warning for the guest (negative)", wa3.get("price") == wa0.get("price"), f"host price warnings {wa0.get('price')} -> {wa3.get('price')}")
    # mutation: without the trainwarn refresh (expected: the guest's panel keeps the old price state)
    feature(b, "trainwarn", False)
    try:
        c(a, "res 5000")
        time.sleep(3)
        c(a, "res 0")
        time.sleep(4)
        w4 = c(b, "uwarn")
        c(b, f"act {TRAIN_ACT} {UNIT}")
        time.sleep(3)
        w5 = c(b, "uwarn")
        res(78, "mutation trainwarn off", None, f"guest price warnings {w4.get('price')} -> {w5.get('price')} (a missing warning here is the old bug)")
    finally:
        feature(b, "trainwarn", True)
    c(a, "res 5000")
    c(b, f"tag {hb} - Selected")


def none_running(r):
    return r.get("cur") in (0, -1, None)


def stage_research():
    c(a, "res 5000")
    r0 = c(a, "research")
    if not none_running(r0):
        print(f"research already running: {r0.get('cur')}", flush=True)
    rid = None
    for cand in (1, 25, 2, 3, 4, 5, 6, 7, 8):
        if not none_running(c(a, "research")):
            rid = c(a, "research").get("cur")
            break
        if str(cand) in str(r0.get("done", "")).split(","):
            continue
        c(a, f"cmd RunResearchCommand param {cand} late")
        if wait_until(lambda: not none_running(c(a, "research")), 4):
            rid = c(a, "research").get("cur")
            break
    if rid is None:
        res(81, "a research runs (setup)", False, f"none of the ids started on the host; {c(a, 'research')}")
        return
    time.sleep(3)
    ra, rb = c(a, "research"), c(b, "research")
    res(81, "research runs before the cancel (negative)", ra.get("cur") == rid and rb.get("cur") == rid,
        f"host {ra.get('cur')} prog {ra.get('prog')}, guest {rb.get('cur')}")
    mA = mark("A")
    c(b, f"cmd CloseResearchCommand param {rid} late")
    stop_h = wait_until(lambda: none_running(c(a, "research")), 6)
    stop_g = wait_until(lambda: none_running(c(b, "research")), 4)
    res(81, "guest cancels the research", bool(stop_h) and bool(stop_g),
        f"host {c(a, 'research').get('cur')} guest {c(b, 'research').get('cur')}; host '{since('A', mA, 'CloseResearch')[-1:]}'")


def cursor(x, z):
    """The guest's mouse on the ground: the game's own cursor (uicursor, TestApiUi), the mod's ground override and the
    virtual partner-view mouse (umouse) all at (x, z)."""
    r = c(b, f"uicursor {x:.1f} {z:.1f}")
    c(b, f"ground {x:.1f} {z:.1f}")
    c(b, f"umouse {x:.1f} {z:.1f}")
    return r.get("ok", False)


def cursor_off():
    for cmd in ("uicursor off", "ground off", "umouse off"):
        c(b, cmd)


def ray_at():
    r = c(a, "uray")
    return (r["x"], r["z"]) if r.get("active") and "x" in r else None


def cast_ray():
    c(a, "res 900 Souls")
    time.sleep(1.0)
    c(b, f"cmd SpellTypeChangeCommand param {RAY} late")
    time.sleep(1.0)
    c(b, "cmd SpellCastCommand late")
    return wait_until(ray_at, 6, 0.2)


def stage_ray():
    c(a, "res 5000")
    c(a, "res 900 Souls")
    ob = c(b, "spellstate")
    if not ob.get("obeliskLevel"):
        c(a, f"spawn {OBELISK} {CX + 20:.1f} {CZ:.1f}")
        time.sleep(6)
        ob = c(b, "spellstate")
    unselect_all(b)
    x1, z1 = CX + 6, CZ + 4
    cur_ok = cursor(x1, z1)
    time.sleep(0.6)
    mA, mB = mark("A"), mark("B")
    p = cast_ray()
    res(83, "guest ray starts on the host", p is not None and dist(p, (x1, z1)) < 4,
        f"ray at {p}, aim {x1:.1f} {z1:.1f}; obelisk level {ob.get('obeliskLevel')}, cursor {cur_ok}; {since('A', mA, 'guest ray started')[-1:]} {since('B', mB, 'guest spell cast without a type')[-1:]}")
    if p is None:
        cursor_off()
        return
    fx_a, fx_b = c(a, "ufx"), c(b, "ufx")
    x2, z2 = x1 + 14, z1 - 6
    cursor(x2, z2)
    follow = wait_until(lambda: (lambda q: q if q and dist(q, (x2, z2)) < 2.5 else None)(ray_at()), 3, 0.15)
    res(83, "host ray follows the guest's mouse", bool(follow), f"ray {ray_at()} target {x2:.1f} {z2:.1f}, host sees partner at {c(a, 'uray').get('pgx')} {c(a, 'uray').get('pgz')}")
    res(84, "spell effects on the guest", fx_b.get("effects", 0) > 0 or fx_b.get("shown", 0) > 0,
        f"host effects {fx_a.get('effects')} sent {fx_a.get('sent')}; guest effects {fx_b.get('effects')} shown {fx_b.get('shown')} per {fx_b.get('per')}")
    t0 = time.time()
    c(b, "cmd SpellCancelCommand late")
    ended = wait_until(lambda: not c(a, "uray").get("active"), 2.5, 0.1)
    dt = time.time() - t0
    res(83, "right click ends the ray at once", bool(ended) and dt < 1.5,
        f"{dt:.2f} s; guest '{since('B', mB, 'guest ray stopped')[-1:]}' host '{since('A', mA, 'guest ray ended')[-1:]}'; guest myRay {c(b, 'uray').get('myRay')}")
    # second click fixes the ray (the game's own rule), the mouse no longer moves it
    time.sleep(2.0)
    cursor(x1, z1)
    time.sleep(0.5)
    p2 = cast_ray()
    if p2 is None:
        res(83, "second click fixes the ray", None, "second cast did not start (cooldown or souls): not a proof")
    else:
        c(b, "cmd SpellCastCommand late")
        fixed = wait_until(lambda: c(a, "uray").get("fixed"), 3, 0.2)
        here = ray_at()
        cursor(x2, z2)
        time.sleep(2.0)
        still = ray_at()
        res(83, "second click fixes the ray", bool(fixed) and (still is None or dist(still, here) < 1.5),
            f"fixed {bool(fixed)}, ray {here} -> {still} while the mouse moved to {x2:.1f} {z2:.1f}")
        c(b, "cmd SpellCancelCommand late")
        wait_until(lambda: not c(a, "uray").get("active"), 15, 0.5)
    cursor_off()
    c(b, "cmd SpellCancelCommand late")


def fx_per(r):
    out = {}
    for kv in str(r.get("per", "")).split():
        k, _, v = kv.partition("=")
        out[k] = int(v)
    return out


def kill_citizens(n):
    cits = c(a, f"find Citizen {n * 3}").get("ids", "").split()[:n]
    for e in cits:
        c(a, f"set {e} Health currentHealth 0")
    return cits


def stage_fx():
    f0a, f0b = c(a, "ufx"), c(b, "ufx")
    cits = kill_citizens(12)
    c(a, "timecmd 5")
    best = None
    t0 = time.time()
    # the green mist (corpseSmellPrefab) rises over unburied dead only after a while: the 0.3.10 test (test_mist.py)
    # waited up to 8 x 20 s at timecmd 5; stop early once the host shows some and the guest had 3 s to follow
    seen_at = None
    while time.time() - t0 < 160:
        ra, rb = c(a, "ufx"), c(b, "ufx")
        if best is None or ra.get("effects", 0) > best[0].get("effects", 0) or (ra.get("effects", 0) == best[0].get("effects", 0) and rb.get("effects", 0) > best[1].get("effects", 0)):
            best = (ra, rb)
        if ra.get("effects", 0) > 0 and seen_at is None:
            seen_at = time.time()
            print(f"    first effects on the host after {seen_at - t0:.0f} s: {ra.get('per')}", flush=True)
        if seen_at and time.time() - seen_at > 3 and best[1].get("effects", 0) > 0:
            break
        time.sleep(1.0)
    c(a, "timecmd 3")
    ra, rb = best
    pa, pb = fx_per(ra), fx_per(rb)
    missing = sorted(k for k in pa if k not in pb)
    res(84, "death effects mirrored (mist etc.)", ra.get("effects", 0) > 0 and not missing if ra.get("effects", 0) > 0 else None,
        f"{len(cits)} citizens killed; host {ra.get('per')} | guest {rb.get('per')}; missing on the guest {missing}")
    pk = wait_until(lambda: (lambda x, y: (x, y) if x == y else None)(c(a, "ufx").get("pickables"), c(b, "ufx").get("pickables")), 6)
    na, nb = c(a, "ufx").get("pickables"), c(b, "ufx").get("pickables")
    res(84, "loot / gems equal", bool(pk) if (na or 0) > 0 else None, f"host {na} guest {nb} (before {f0a.get('pickables')}/{f0b.get('pickables')})")
    ea, eb = c(a, "ufx").get("exploded"), c(b, "ufx").get("exploded")
    res(84, "flying trees", (eb or 0) > 0 if (ea or 0) > 0 else None, f"host {ea} guest {eb}, guest flying {c(b, 'ufx').get('flying')} (needs a meteorite near trees)")


def stage_tomb():
    t0a, t0b = c(a, "utomb 0").get("count", 0), c(b, "utomb 0").get("count", 0)
    have = ids(a, "BuildingBase", CEMETERY)
    if not have:
        new = place(a, CEMETERY, CX, CZ)
        print(f"host cemetery {sorted(new)}", flush=True)
    if not ids(a, "BuildingBase", GRAVEDIGGER):
        new = place(a, GRAVEDIGGER, CX, CZ)
        print(f"host gravediggers {sorted(new)}", flush=True)
    fast_until_built()
    cits = kill_citizens(6)
    c(a, "timecmd 5")
    grew = wait_until(lambda: c(a, "utomb 0").get("count", 0) > t0a, 40, 2)
    c(a, "timecmd 3")
    eq = wait_until(lambda: (lambda x, y: (x, y) if x == y else None)(c(a, "utomb 0").get("count"), c(b, "utomb 0").get("count")), 10, 1)
    na, nb = c(a, "utomb 0").get("count"), c(b, "utomb 0").get("count")
    res(85, "tombstones on the guest", bool(eq) and na > t0a if grew else None,
        f"{len(cits)} citizens killed; host {t0a} -> {na}, guest {t0b} -> {nb}" + ("" if grew else " (the host made no tombstone: setup, not a proof)"))
    lst = c(a, "utomb 3").get("list", [])
    if lst:
        x, z = lst[0]["x"], lst[0]["z"]
        ha_, hb_ = c(a, f"unear {x} {z} 6").get("hist", {}), c(b, f"unear {x} {z} 6").get("hist", {})
        res(85, "grave models near the first tombstone", None, f"host {ha_} guest {hb_}")
    res(85, "undead graves", None, "not covered here (needs the summon spell or an undead mission)")


def castle():
    tp = c(a, "find TowerPlaceReference 60").get("ids", "").split()
    for e in tp:
        if "TownHall" in c(a, f"comps {e}").get("comps", ""):
            return e
    return tp[0] if tp else None


def on_tower(d):
    return c(d, "utower").get("onTower", 0)


def ensure_ranged(n=3):
    """At least n own ranged units (RangeUnit) on the guest. City of Joy has none and its barracks trains melee
    (UNIT 66): find the 6.7 trainer building whose UnitTrainer type is an archer one, let the guest build it like a
    player (host spawn only as fallback), then train a RangeUnit object there on the host."""
    rng = ids(b, "RangeUnit", n=400)
    have = [u["id"] for u in army(b, 60) if u["id"] in rng]
    if len(have) >= n:
        return have[:n]
    robj = [o for o in c(a, "bldobj RangeUnit 0 900").get("objs", [])
            if "Enemy" not in c(a, f"bldprefab {o}").get("comps", "").split(" ")]
    trainers = {}
    for o in c(a, "bldobj UnitTrainer 0 900").get("objs", []):
        pf = c(a, f"bldprefab {o}")
        if "BuildingBase" not in pf.get("comps", ""):
            continue
        trainers[o] = c(a, f"trainer {pf.get('id')}").get("name")
    print(f"ranged: own RangeUnit objs {robj}; trainer buildings {trainers}", flush=True)
    arch = [o for o, nm in trainers.items() if nm and re.search("arch|range|bow", nm, re.I)]
    if not arch or not robj:
        print("ranged: no archer trainer building / no player RangeUnit prefab found", flush=True)
        return have
    bo = arch[0]
    building = ids(a, "InConstruction")
    hs = sorted(ids(a, "BuildingBase", bo) - building)
    how = "existing"
    if not hs:
        new = place(b, bo, CX + 18, CZ - 6)
        how = "guest built"
        if not new:
            r = c(a, f"spawn {bo} {CX + 18:.1f} {CZ - 6:.1f}")
            new = {r.get("id")} if r.get("ok") else set()
            how = f"host spawn ({r.get('error', 'ok')})"
        print(f"ranged: archer building {bo} {how}: host {sorted(new)}", flush=True)
        if not new:
            return have
        fast_until_built()
        hs = sorted(new)
    h = hs[0]
    for uo in robj:
        select_ids(a, [h])
        q0 = qcount(a, h)
        for _ in range(n + 1):
            c(a, f"cmd UnitTrainCommand param {uo} late")
            time.sleep(0.3)
        q1 = qcount(a, h)
        c(a, f"tag {h} - Selected")
        print(f"ranged: train object {uo} at {h}: queue {q0} -> {q1}", flush=True)
        if q1 > q0:
            break
    c(a, "timecmd 5")
    wait_until(lambda: len([u for u in army(b, 60) if u["id"] in ids(b, "RangeUnit", n=400)]) >= n, 180, 3)
    c(a, "timecmd 3")
    rng = ids(b, "RangeUnit", n=400)
    have = [u["id"] for u in army(b, 60) if u["id"] in rng]
    print(f"ranged: guest own RangeUnits {len(have)}", flush=True)
    return have[:n]


def stage_tower():
    hc = castle()
    gc = guest_ids([hc])[0] if hc else None
    if not hc or gc in (None, "null"):
        res(87, "castle on both", False, f"host {hc} guest {gc}")
        return
    sold = ensure_ranged(3)
    rng = ids(b, "RangeUnit", n=400)
    if not sold:
        ensure_army(6)
        sold = [u["id"] for u in army(b, 60)][:3]
    if not sold:
        res(87, "guest soldiers", False, "no own units")
        return
    n0 = on_tower(a)
    unselect_all(a)
    select_ids(b, sold)
    r = c(b, f"cmd UnitToTowerCommand param 0 target {gc} late")
    c(a, "timecmd 5")
    hs = host_ids(sold)
    print(f"    tower: host castle {hc} guest castle {gc}; guest cmd {str(r)[:200]}", flush=True)
    for k in range(2):
        time.sleep(1.5)
        print(f"    uq tower host t{k} {str(c(a, 'uq ' + ' '.join(hs)))[:700]}", flush=True)
    up = wait_until(lambda: on_tower(a) > n0, 40, 1)
    c(a, "timecmd 3")
    time.sleep(2)
    eq = wait_until(lambda: on_tower(a) == on_tower(b), 6)
    res(87, "guest soldiers onto the castle", bool(up) and bool(eq),
        f"{len(sold)} soldiers ({'ranged' if set(sold) <= rng else 'any'}), on towers host {n0} -> {on_tower(a)} guest {on_tower(b)}; {r.get('error', '')}")
    unselect_all(b)
    if not up:
        return
    p = pos(a, hc)
    mA = mark("A")
    select_ids(b, [gc])
    c(b, "cmd TowerActionSwitchCommand param 50 late")
    time.sleep(1.5)
    sw = since("A", mA, "TowerActionSwitch")
    res(87, "move-out button stays local (towerlocal)", not sw, f"host log {sw[-1:]}")
    c(b, f"ground {p[0] + 12:.1f} {p[1] + 8:.1f}")
    c(b, "cmd UnitOutTowerCommand param -1 late")
    down = wait_until(lambda: on_tower(a) <= n0 and on_tower(b) <= n0, 15, 0.5)
    res(87, "guest moves the soldiers out", bool(down),
        f"on towers host {on_tower(a)} guest {on_tower(b)}; host '{since('A', mA, 'UnitOutTower')[-1:]}' (ground click made as its command: no world click in the test API)")
    c(b, "ground off")
    unselect_all(b)


def stage_fog():
    # Review #105: only wave enemies carry HideUnitInFog; use the intersection and spawn a wave when it is too small
    def fogged():
        return set(ids(a, "Enemy", n=4096)) & set(ids(a, "Components.RawComponents.HideUnitInFog", n=4096))
    en = fogged()
    print(f"enemies with HideUnitInFog: {len(en)} (enemies {len(ids(a, 'Enemy', n=4096))})", flush=True)
    if len(en) < 2 and SAVE.startswith("sandbox"):
        print("sandbox wave:", c(a, "sbwave preset 0").get("log"), c(a, "sbwave spawn").get("log"), flush=True)
        en = wait_until(lambda: (lambda f: f if len(f) >= 5 else None)(fogged()), 40, 2) or fogged()
        print(f"after wave: {len(en)}", flush=True)
    alive = [e for e in sorted(en) if (c(a, f"ufog {e}").get("list") or [{}])[0].get("v") not in ("-", None)]
    if len(alive) < 2:
        res(105, "enemies in fog visible on the guest", None, f"only {len(alive)} enemies with fog state in this save (use the sandbox run)")
        return
    gmap = dict(zip(alive, guest_ids(alive)))
    alive = [e for e in alive if gmap[e] != "null"]
    if len(alive) < 2:
        res(105, "enemies in fog visible on the guest", False, f"only {len(alive)} fogged enemies mapped to the guest")
        return
    near, far = alive[:4], alive[4:5]
    for k, e in enumerate(near):
        c(a, f"teleport {e} {CX + 4 + k * 2:.1f} {CZ - 4:.1f}")

    def vis(d, lst):
        return [x.get("v") for x in c(d, "ufog " + " ".join(lst)).get("list", [])]
    gnear = [gmap[e] for e in near]
    ok = wait_until(lambda: (lambda h, g: len(h) == len(near) and len(g) == len(near) and all(v == 0 for v in h) and all(v == 0 for v in g))(vis(a, near), vis(b, gnear)), 10, 0.5)
    res(105, "enemies next to the town visible on the guest", bool(ok), f"host {vis(a, near)} guest {vis(b, gnear)}")
    if far:
        ha_, gb_ = vis(a, far), vis(b, [gmap[far[0]]])
        res(105, "far enemy as hidden as on the host (negative)", ha_ == gb_ if ha_ and ha_[0] == 1 else None, f"host {ha_} guest {gb_}")
    for e in near:
        c(a, f"set {e} Health currentHealth 0")


# ---------------------------------------------------------------- main

CX = CZ = 0.0
a, b, joined = start(SAVE)
res(0, "join", joined)
if not joined:
    print("==== 0 pass / 1 fail")
    sys.exit(1)
try:
    time.sleep(8)
    print("host res:", c(a, "res 5000"))
    time.sleep(1.5)
    cg = c(b, "buildinfo").get("camground")
    CX, CZ = (float(v.replace(",", ".")) for v in cg.split()) if cg else (0.0, 0.0)
    print(f"centre (guest camera) {CX:.1f} {CZ:.1f}; stages {STAGES}", flush=True)
    for s in STAGES:
        t0 = time.time()
        print(f"---- stage {s}", flush=True)
        fn = globals().get(f"stage_{s}")
        if fn is None:
            res(0, f"stage {s}", False, "unknown stage")
            continue
        try:
            fn()
        except Dead:
            raise
        except Exception as ex:   # a bot bug in one stage must not hide the others
            res(0, f"stage {s} ran", False, f"{type(ex).__name__}: {ex}")
        print(f"---- stage {s} took {time.time() - t0:.0f} s", flush=True)
    errs = since("A", 0, r"ERROR|Exception") + since("B", 0, r"ERROR|Exception")
    res(0, "no mod errors in the logs", not errs, f"{len(errs)} {errs[:3]}")
except Dead as ex:
    res(0, "copies alive", False, str(ex))
finally:
    for is_a, name in list(TOGGLED):
        call(a if is_a else b, f"feature {name} on")
    for cmd in ("uicursor off", "umouse off", "ground off", "udrag stop", "uflag stop"):
        call(b, cmd)
    for d in (a, b):
        call(d, "timecmd 3")
npass = sum(1 for r in results if r[2] is True)
nfail = sum(1 for r in results if r[2] is False)
print(f"==== {npass} pass / {nfail} fail")
sys.exit(0 if nfail == 0 else 1)
