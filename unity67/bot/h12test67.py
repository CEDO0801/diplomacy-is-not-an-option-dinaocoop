"""0.4.1 H12 bot: checks the fixes for review "Hoch 1" (a host click made during a guest build replay is
deferred and made afterwards, not lost) and "Hoch 2" (queued guest state does not survive a world or connection
change). Plan: D:/coop-test/src/dinao-coop-u67/_proposal-H12.md section 5; note: D:/coop-test/dinao-u67/H12-BOT.md.

Usage like the other pair bots (run-pairtest.ps1): h12test67.py "<save>" "<stages>"
  stages (comma list; "", "x", "all" = all): defer, deferwall, deferrot, worldchg, connchg
  options after a colon, joined with "+":
    defer:1+3        only these frame offsets k (default 1..5); also deferwall:2, deferrot:2 (default k=2)
    deferrot:rotate+cancel   only these variants (rotate, cancel, canceltotal, select); numbers = k
    worldchg:hold    only this line (hold, freeze)
Result lines: [#H1|H2 <stage> ...] PASS|FAIL|INFO <details>; "[BLOCKED] ..." counts as FAIL, never as PASS.
Needs the test ops bldarm/blddefer/bldhold (DLL with the H12 fix, DINAO_COOP_TESTMODE=1). Test copies only
(ports 47811/47812). The helpers are copies of the fparity67/fsession67 ones (no new infrastructure)."""
import math
import re
import sys
import time

from pair67 import call, start
from fsesslib67 import Mark, res, finish, until, ss, ingame, clock, both_in_game, save_names, st

SAVE = sys.argv[1] if len(sys.argv) > 1 else "sandbox:0"
ARG = sys.argv[2] if len(sys.argv) > 2 else "all"
STAGES = ("defer", "deferwall", "deferrot", "worldchg", "connchg")
ROW = {"defer": "H1", "deferwall": "H1", "deferrot": "H1", "worldchg": "H2", "connchg": "H2"}
HOUSE, WALL = 91, 171
ALT = (113, 108, 109, 89)  # another building for the select variant: barracks, towers, farm
RADII = (14, 22, 30, 38, 46, 54, 62, 70, 78, 86)  # h12a: 46 m ran out after ~12 houses (hw1b: "skipped 40")
ANGLES = 12  # h12a: was 8 directions per ring
HGAP = 20  # h12a: house spots keep 20 m from every used point; 9 m let the guest's house (dx 5, dz 10) cover spot A (hw1b defer k=1/2)
NO_OPS = "test op fehlt (bldarm/blddefer/bldhold: alte DLL ohne H12-Fix oder DINAO_COOP_TESTMODE=1 fehlt)"
USED = []    # (x, z) of every point this bot clicked or built at
BAD = set()  # (copy, obj, x, z): spots the game refused
TEST_SAVE = []


class Blocked(Exception):
    pass


def check(ok, detail):
    if not ok:
        raise AssertionError(str(detail))


def c(d, cmd):
    r = call(d, cmd)
    check(r and not r.get("dead") and r.get("ok", True) and not r.get("error"), (cmd, r))
    return r


def wait(fn, why, secs=8, step=.25):
    result = until(fn, secs, step)
    check(result, why)
    return result


def dist(p, q):
    return math.hypot(p[0] - q[0], p[1] - q[1])


def xz(e):
    return (e["x"], e["z"])


def centre(d):
    vals = c(d, "buildinfo").get("camground", "").replace(",", ".").split()
    if len(vals) != 2:
        raise Blocked("no camera ground point")
    return tuple(round(float(x), 1) for x in vals)


def aim(d, x, z, host=False):
    """Mouse at x z. The host also gets its own mouse ground (umouse: HostWall points and the deferral read it)
    and a move of its preview, like fbuild67.point()."""
    for cmd in (("uicursor", "ground", "umouse") if host else ("uicursor", "ground")):
        c(d, f"{cmd} {x:.1f} {z:.1f}")
    if host:
        call(d, f"cmd ConstructionMoveCommand pos {x:.1f} {z:.1f} late")
    time.sleep(.25)


def leave(d, host=False):
    call(d, "cmd ConstructionCancelTotalCommand late")
    time.sleep(.3)
    for cmd in (("ground", "uicursor", "umouse") if host else ("ground", "uicursor")):
        call(d, cmd + " off")


def preview(d, obj):
    c(d, f"cmd ConstructionSelectCommand param {obj}")
    if not until(lambda: c(d, "pbuild state")["obj"] == obj, 2, .15):
        raise Blocked(f"unavailable building {obj}")


def holding(d):
    return c(d, "pbuild state")["obj"]


def wall_held(d):
    """h12a: the wall a copy is drawing a line with, -1 without a line. In a line with points the game's
    _constructionEntity is gone, so 'pbuild state' obj (BuildState.CurrentObject) reads -1 (hw1b deferwall); the
    game's own _buildingObjectId (buildinfo obj) still names the wall. Needs at least one recorded corner."""
    w = c(d, "pbuild wall")
    return int(c(d, "buildinfo").get("obj", -1)) if w["corners"] >= 1 else w["obj"]


def held(d, obj):
    return wall_held(d) if obj == WALL else holding(d)


def spot(d, who, origin, obj, pts=lambda x, z: ((x, z),), host=False, gap=9):
    """First legal spot around origin (fparity67.spot). pts(x, z) = all points the caller will use there; they
    stay gap metres away from everything in USED. Returns the snapped preview position (x, z)."""
    last = None
    skipped = 0
    for j, r in enumerate(RADII):
        for i in range(ANGLES):
            t = (i + .5 * (j % 2)) * 2 * math.pi / ANGLES  # every second ring turned by half a step
            x = round(origin[0] + r * math.cos(t), 1)
            z = round(origin[1] + r * math.sin(t), 1)
            if (who, obj, x, z) in BAD or any(dist(p, q) < gap for p in pts(x, z) for q in USED):
                skipped += 1
                continue
            aim(d, x, z, host)
            info = c(d, "buildinfo")
            cur = c(d, "pbuild state")["cursor"]
            last = (x, z, {k: info.get(k) for k in ("obj", "allowed", "resources", "camground")}, cur)
            if cur is None and obj == WALL:  # wall preview has no single cursor: use the aimed point
                cur = {"x": x, "z": z}
            if (cur and info.get("obj") == obj
                    and str(info.get("allowed")).lower() == str(info.get("resources")).lower() == "true"
                    and dist(xz(cur), (x, z)) <= 4
                    and not any(dist(xz(cur), q) < gap - 3 for q in USED)):
                return (round(cur["x"], 1), round(cur["z"], 1))
            BAD.add((who, obj, x, z))
    raise Blocked(f"no legal spot for {obj} on {who}; last {last}; skipped {skipped}")


def houses(d):
    r = c(d, f"bldstate {HOUSE} 4096")
    check(r["count"] == len(r["b"]), "truncated house list")
    return {e["hid"]: e for e in r["b"]}


def near(d, p, r=3.0):
    return [h for h in houses(d).values() if dist(xz(h), p) < r]


def sections(d):
    r = call(d, "find SectionBuilding 3000 not CurrentBuildingForConstruction")
    return set(r.get("ids", "").split()) if r.get("ok") else set()


def defer_state(d):
    return c(d, "blddefer")


def p2(d, cmd):
    r = call(d, "p2" + cmd)
    if r.get("blocked"):
        raise Blocked(r["blocked"])
    if "unknown command" in (r.get("error") or "").lower():
        raise Blocked("p2build is not registered (TestApiParity2)")
    check(r.get("ok") and not r.get("failure"), (cmd, r))
    return r


def angle(d):
    return (p2(d, "build state").get("cursor") or {}).get("angle")


def placed(d):
    return {x["id"]: x for x in p2(d, "build placed")["placed"]}


def settled(a, b, secs=120):
    """Guest joined (again) and stable: fparity67.rejoin_settled without the 'not ready first' wait."""
    def ready():
        x, y = ss(a), ss(b)
        return x.get("guestReady") and y.get("puppetActive") and not y.get("pending") and y.get("scene") == "GameWorld"
    wait(ready, ("guest not ready", ss(a), ss(b)), secs, 1)
    time.sleep(3)
    wait(ready, ("guest not stable", ss(a), ss(b)), secs, 1)
    t = clock(b)
    wait(lambda: clock(b) > t, "guest clock stopped", 15)


def require_ops(a, b):
    """None, or why the H12 test ops are not usable (old DLL, no test mode)."""
    ra, rb = call(a, "blddefer"), call(b, "blddefer")
    if not ra.get("ok") or "deferred" not in ra or not rb.get("ok") or "worldDrops" not in rb:
        return f"{NO_OPS}; A {str(ra)[:90]} B {str(rb)[:90]}"
    if ra.get("role") != "Host" or rb.get("role") != "Guest":
        return f"roles: A {ra.get('role')} B {rb.get('role')}"
    for cmd in ("bldarm off", "bldhold off"):
        r = call(a, cmd)
        if not r.get("ok"):
            return f"{NO_OPS}; {cmd}: {str(r)[:90]}"
    return None


def clean(a, b):
    call(a, "bldarm off")
    call(a, "bldhold off")
    leave(b)
    leave(a, True)


# ---------------------------------------------------------------- H1: one armed host click during a guest house replay

def armed_click(a, b, k, kind, extra, host_obj, before_arm=None):
    """The host holds host_obj at its spot A (already aimed). The guest builds a house at a new spot B; the host
    click 'kind' is made k frames after the host started that replay. Returns the observations."""
    preview(b, HOUSE)
    pb = spot(b, "B", centre(b), HOUSE, gap=HGAP)
    USED.append(pb)
    guest_angle = angle(b) if kind == "rotate" else None
    now = held(a, host_obj)
    check(now == host_obj, f"host no longer holds {host_obj} before the click: {now} (pbuild obj {holding(a)})")
    if before_arm:
        before_arm()
    old_a, old_b = houses(a), houses(b)
    d0 = defer_state(a)
    m = Mark()
    arm = c(a, f"bldarm {k} {kind}{extra}")
    check(arm.get("armed") is True, arm)
    c(b, "cmd ConstructionBuildCommand late")
    fired = until(lambda: (d if (d := defer_state(a))["armFiredFrame"] >= 0 else None), 15, .1)
    if not fired:
        sent = m.since("B", "guest -> host build:")
        raise AssertionError(f"armed click never made: no guest replay started on the host (guest sent {len(sent)}, "
                             f"host {({x: defer_state(a)[x] for x in ('replayStarts', 'builds', 'hold', 'armed')})})")
    def quiet():
        d = defer_state(a)
        done = d["replayed"] - d0["replayed"] + d["dropped"] - d0["dropped"] >= d["deferred"] - d0["deferred"]
        return d if d["waiting"] == 0 and not d["clickRunning"] and not d["replayRunning"] and done else None
    d1 = until(quiet, 15, .2)
    check(d1, f"deferred click still waiting or running: {defer_state(a)}")
    time.sleep(.6)
    d1 = defer_state(a)
    arm_log = m.since("A", "test: armed host click")
    run = re.search(r"replay running (True|False)", arm_log[-1]) if arm_log else None
    log_def = m.since("A", "build replay: host click deferred")
    log_rep = m.since("A", "build replay: deferred host click replayed")
    all_a = [ln for ln in m.since("A", "build replay: ")]
    order = (bool(log_def) and bool(log_rep) and all_a.index(log_def[0]) < all_a.index(log_rep[0]))
    guest_new = until(lambda: [h for h in near(a, pb) if h["hid"] not in old_a], 12, .3) or []
    return dict(k=k, kind=kind, pb=pb, old_a=old_a, old_b=old_b, m=m, d1=d1, guest_angle=guest_angle,
                deferred=d1["deferred"] - d0["deferred"], replayed=d1["replayed"] - d0["replayed"],
                dropped=d1["dropped"] - d0["dropped"], after=d1["armFiredAfter"],
                running=run.group(1) == "True" if run else None, order=order, guest_new=guest_new,
                log_def=(log_def or ["-"])[-1][-170:], log_rep=(log_rep or ["-"])[-1][-170:],
                built=len(m.since("A", "host built guest building ")))


def guest_house_ok(a, b, o):
    """The guest's house is on both sides at B, once."""
    check(len(o["guest_new"]) == 1, f"guest house at B {o['pb']}: {len(o['guest_new'])} new houses there (expected 1)")
    hid = o["guest_new"][0]["hid"]
    wait(lambda: hid in houses(b), "guest house not mirrored to the guest", 12)
    hb = houses(b)[hid]
    check(dist(xz(hb), o["pb"]) < 1.5, ("guest house position on the guest", o["pb"], xz(hb)))
    return hid


def deferred_ok(o):
    """True = deferred and replayed (logs in order), None = the click was not deferred at all."""
    if o["deferred"] == 0:
        return None
    check(o["dropped"] == 0, f"deferred host click dropped: {o['d1'].get('lastDeferred')}")
    check(o["replayed"] >= 1, f"deferred but not replayed: {o['d1']}")
    check(o["order"], f"log order: deferred '{o['log_def']}' replayed '{o['log_rep']}'")
    return True


def facts(o):
    return (f"armFiredAfter {o['after']}, replay running {o['running']}, deferred +{o['deferred']} "
            f"replayed +{o['replayed']} dropped +{o['dropped']}")


def stage_defer(a, b, opts):
    ks = [int(x) for x in opts if x.isdigit()] or [1, 2, 3, 4, 5]
    c(a, "res 5000")
    hits = []
    for k in ks:
        name = f"defer k={k}"
        try:
            preview(a, HOUSE)
            pa = spot(a, "A", centre(a), HOUSE, host=True, gap=HGAP)
            USED.append(pa)
            aim(a, pa[0], pa[1], True)
            o = armed_click(a, b, k, "build", f" at {pa[0]:.1f} {pa[1]:.1f}", HOUSE)
            was = deferred_ok(o)
            gid = guest_house_ok(a, b, o)
            new_a = until(lambda: (n if len(n := {h: e for h, e in houses(a).items() if h not in o["old_a"]}) >= 2 else None), 10, .3) \
                or {h: e for h, e in houses(a).items() if h not in o["old_a"]}
            at_a = [h for h, e in new_a.items() if dist(xz(e), pa) < 1.5]
            off = sorted(round(dist(xz(e), pa), 1) for h, e in new_a.items() if h != gid)
            if not at_a:
                raise AssertionError(f"host click lost or misplaced: no house at A {pa} (other new houses {off} m from A); {facts(o)}; "
                                     f"last replayed: {o['d1'].get('lastReplayed')}")
            check(len(new_a) == 2, f"{len(new_a)} new houses on the host, expected 2 (A {pa}, B {o['pb']}): "
                                   f"{[xz(e) for e in new_a.values()]}; {facts(o)}")
            wait(lambda: at_a[0] in houses(b), "host house at A not mirrored to the guest", 12)
            check(dist(xz(houses(b)[at_a[0]]), pa) < 1.5, ("host house position on the guest", pa, xz(houses(b)[at_a[0]])))
            check(holding(a) == HOUSE, f"host no longer holds HOUSE: {holding(a)}; {facts(o)}")
            if was:
                hits.append(k)
                res("H1", name, True, f"{facts(o)}; houses A {pa} B {o['pb']} on both sides, host still holds {HOUSE}; {o['log_rep']}")
            else:
                why = "click made after the replay had ended (normal host click)" if o["running"] is False \
                    else "replay was running at the click but nothing was deferred (last replay frame?)"
                res("H1", name, None, f"{why}; {facts(o)}; houses A and B on both sides, host holds {HOUSE}")
        except Blocked as ex:
            res("H1", name, False, "[BLOCKED] " + str(ex))
        except Exception as ex:
            res("H1", name, False, f"{type(ex).__name__}: {ex}")
        finally:
            clean(a, b)
    need = min(2, len(ks))
    res("H1", "defer coverage", len(hits) >= need, f"k really deferred during the replay: {hits} of {ks} (needs {need})")


def probe(a, p2_):
    """h12b diagnostic: game preview entities with the cursor 6 m off the line end (not a check)."""
    aim(a, p2_[0], p2_[1] + 6, True)
    time.sleep(.3)
    n = c(a, "pbuild wall")["preview"]
    aim(a, p2_[0], p2_[1], True)
    return n


def wall_control(a, b, p1, p2_):
    """h12b diagnostic: the same host line p1 -> p2 again, no guest building, no deferral (not a check)."""
    clean(a, b)
    time.sleep(.5)
    preview(a, WALL)
    sec = sections(a)
    aim(a, p1[0], p1[1], True)
    c(a, "cmd ConstructionBuildCommand late")
    if not until(lambda: c(a, "pbuild wall")["corners"] == 1, 4, .2):
        return (-1, -1, -1)  # not 0: then the row stays a normal check
    pv1 = probe(a, p2_)
    time.sleep(.3)
    c(a, "cmd ConstructionBuildCommand late")
    if not until(lambda: c(a, "pbuild wall")["corners"] == 2, 4, .2):
        return (pv1, -1, -1)
    pv2 = probe(a, p2_)
    time.sleep(2.05)
    c(a, "cmd ConstructionBuildCommand late")
    until(lambda: c(a, "pbuild wall")["corners"] == 0, 4, .2)
    na = until(lambda: sections(a) - sec, 10, .5) or set()
    return (pv1, pv2, len(na))


def stage_deferwall(a, b, opts):
    ks = [int(x) for x in opts if x.isdigit()] or [1, 2, 3, 4, 5]
    c(a, "res 5000")
    hits = []
    built_ok = []
    for k in ks:
        name = f"deferwall k={k}"
        closed = False
        try:
            preview(a, WALL)
            check(c(a, "pbuild wall")["corners"] == 0, "host wall line not empty at the start")
            p1 = spot(a, "A", centre(a), WALL, pts=lambda x, z: ((x, z), (x + 6, z)), host=True, gap=12)
            p2_ = (round(p1[0] + 6, 1), p1[1])
            USED.extend((p1, p2_))
            sec_a, sec_b = sections(a), sections(b)
            aim(a, p1[0], p1[1], True)
            c(a, "cmd ConstructionBuildCommand late")
            wait(lambda: c(a, "pbuild wall")["corners"] == 1, "host wall point 1 not recorded (HostWall.Points)", 4)
            pv1 = probe(a, p2_)  # h12b: game previews with the cursor off the line (1 game point)
            aim(a, p2_[0], p2_[1], True)
            if str(c(a, "buildinfo").get("allowed")).lower() != "true":
                raise Blocked(f"wall path {p1} -> {p2_} obstructed")
            def still():
                w = c(a, "pbuild wall")
                check(w["corners"] == 1 and wall_held(a) == WALL, f"host wall line changed before the click: {w}")
            o = armed_click(a, b, k, "build", f" at {p2_[0]:.1f} {p2_[1]:.1f}", WALL, still)
            was = deferred_ok(o)
            guest_house_ok(a, b, o)
            again = o["m"].since("A", r"host's own wall line set up again")
            if was:
                w = wait(lambda: (s if (s := c(a, "pbuild wall"))["corners"] == 2 else None),
                         f"host wall line has not 2 points after the deferred click: {c(a, 'pbuild wall')}; {facts(o)}", 5)
                check(dist(w["points"][1], p2_) < 1, ("point 2", w["points"], p2_))
                pt = o["m"].since("A", r"host wall point 2: .*\(deferred click\)")
                check(pt, f"no log 'host wall point 2 ... (deferred click)'; {o['log_rep']}")
                check(wall_held(a) == WALL, f"host no longer holds WALL: {wall_held(a)} (pbuild obj {holding(a)})")
                hits.append(k)
                res("H1", name, True, f"{facts(o)}; wallPts 2 {w['points']}, line set up again {len(again)}x; {pt[-1][-90:]}")
            else:
                w = c(a, "pbuild wall")
                why = "click made after the replay had ended (normal host click)" if o["running"] is False \
                    else "replay was running at the click but nothing was deferred"
                if w["corners"] != 2:
                    raise AssertionError(f"host wall click lost: line has {w['corners']} points; {why}; {facts(o)}")
                res("H1", name, None, f"{why}; {facts(o)}; line has 2 points")
            pv2 = probe(a, p2_)  # h12b: the same after the deferred point (2 game points if the game took it)
            # same wall on both sides: finish the line with a second click on the last point (fparity67 wall())
            aim(a, p2_[0], p2_[1], True)
            time.sleep(2.05)
            c(a, "cmd ConstructionBuildCommand late")
            closed = bool(until(lambda: c(a, "pbuild wall")["corners"] == 0, 4, .2))
            na = until(lambda: sections(a) - sec_a, 10, .5) or set()
            print(f"diag {name}: game previews off the line: 1 point {pv1}, after the deferred point {pv2}; "
                  f"after the closing click {c(a, 'pbuild wall')['preview']}, new sections {len(na)}", flush=True)
            nb = until(lambda: (n if len(n := sections(b) - sec_b) == len(na) else None), 15, .5) if na else set()
            nb_n = len(sections(b) - sec_b)
            ctl = None
            if not na:
                # h12b precondition: the same line without guest building and without deferral must give a wall,
                # else the spot is not wall ground (h12a3: (5.4,-10.5)->(11.4,-10.5) built 0 sections both ways)
                ctl = wall_control(a, b, p1, p2_)
                print(f"diag {name}: control without guest building at the same line (previews 1 pt, 2 pts, sections): {ctl}", flush=True)
            if ctl is not None and ctl[2] == 0:
                res("H1", name + " wall built", None, f"not testable: the game builds no wall on {p1} -> {p2_} even "
                    f"without guest building and deferral (control {ctl}); line closed {closed}")
            else:
                ok = bool(closed and na and nb is not None and len(nb or ()) == len(na))
                if ok:
                    built_ok.append(k)
                res("H1", name + " wall built", ok,
                    f"line closed {closed}, new wall sections host {len(na)} guest {nb_n} "
                    f"(0 on the host = the game did not take the deferred point or the bot's closing click)"
                    + (f"; control without guest building built {ctl[2]} sections on the same line" if ctl else ""))
        except Blocked as ex:
            res("H1", name, False, "[BLOCKED] " + str(ex))
        except Exception as ex:
            res("H1", name, False, f"{type(ex).__name__}: {ex}")
        finally:
            clean(a, b)
    need = min(2, len(ks))
    res("H1", "deferwall coverage", len(hits) >= need, f"k really deferred during the replay: {hits} of {ks} (needs {need})")
    res("H1", "deferwall built coverage", len(built_ok) >= need, f"wall built after the deferred point: {built_ok} of {ks} (needs {need})")


def stage_deferrot(a, b, opts):
    ks = [int(x) for x in opts if x.isdigit()]
    k = ks[0] if ks else 2
    kinds = [x for x in opts if x in ("rotate", "cancel", "canceltotal", "select")] or ["rotate", "cancel", "canceltotal", "select"]
    c(a, "res 5000")

    def host_ready():
        preview(a, HOUSE)
        pa = spot(a, "A", centre(a), HOUSE, host=True, gap=HGAP)
        USED.append(pa)  # h12a: else the guest house B could be chosen on top of A
        aim(a, pa[0], pa[1], True)
        return pa

    def run(kind, extra=""):
        o = armed_click(a, b, k, kind, extra, HOUSE)
        was = deferred_ok(o)
        gid = guest_house_ok(a, b, o)
        if not was:
            raise Blocked(f"k={k} missed the replay, nothing deferred ({facts(o)}): try deferrot:1")
        return o, gid

    for kind in kinds:
        name = f"deferrot {kind} k={k}"
        try:
            if kind == "rotate":
                host_ready()
                a0 = angle(a)
                if not a0:
                    raise Blocked("host house preview has no orientation")
                cyc = [a0]
                for _ in range(4):  # reference: what four normal "e" turns (rotate param 1) do to the host's preview
                    old = angle(a)
                    p2(a, "build e")
                    cyc.append(wait(lambda: (v if (v := angle(a)) and v != old else None), "host preview did not turn (reference)"))
                check(cyc[4] == a0, f"four turns do not come back to the start: {cyc}")
                o, gid = run("rotate", " param 1")
                a1 = until(lambda: (v if (v := angle(a)) and v != a0 else None), 3, .2) or angle(a)
                check(holding(a) == HOUSE, f"host no longer holds HOUSE: {holding(a)}")
                if a1 == a0:
                    raise AssertionError(f"deferred rotate did not turn the host's preview: still {a0}; {facts(o)}; {o['log_rep']}")
                ga = (placed(a).get(o["guest_new"][0]["id"]) or {}).get("angle")
                if o["guest_angle"] and ga and ga != o["guest_angle"]:
                    raise AssertionError(f"host rotate turned the guest's house: guest preview {o['guest_angle']}, built {ga}")
                # the host's next house carries the turned orientation on both sides
                pa = spot(a, "A", centre(a), HOUSE, host=True, gap=HGAP)
                USED.append(pa)
                aim(a, pa[0], pa[1], True)
                old = set(placed(a))
                c(a, "cmd ConstructionBuildCommand late")
                key, = wait(lambda: (n if len(n := set(placed(a)) - old) == 1 else None), "host house after the rotate not built", 12)
                wait(lambda: key in placed(b), "host house not mirrored", 12)
                ha, hb = placed(a)[key].get("angle"), placed(b)[key].get("angle")
                check(ha == hb == a1, f"host's next house: preview {a1}, host {ha}, guest {hb}")
                info = f"{facts(o)}; preview {a0} -> {a1}, reference for param 1 {cyc[1]} (cycle {cyc[:4]}), next host house {ha} on both sides, guest house {ga}"
                if a1 == cyc[1]:
                    res("H1", name, True, info)
                else:
                    res("H1", name, None, "only the direction differs (rotate direction is not confirmed): " + info)
            elif kind == "cancel":
                # reference: what a normal cancel does to a host that holds a house
                host_ready()
                c(a, "cmd ConstructionCancelCommand late")
                time.sleep(1.2)
                ref = holding(a)
                host_ready()
                o, gid = run("cancel")
                end = until(lambda: (True if holding(a) == ref else None), 3, .2) and ref
                end = ref if end else holding(a)
                check(end == ref, f"deferred cancel: host ends holding {end}, a normal cancel gives {ref}; {facts(o)}; {o['log_rep']}")
                res("H1", name, True, f"{facts(o)}; host ends holding {end} like a normal cancel ({ref}); {o['log_rep'][-80:]}")
            elif kind == "canceltotal":
                host_ready()
                o, gid = run("canceltotal")
                end = until(lambda: holding(a) < 0, 3, .2)
                check(end, f"deferred canceltotal: host still holds {holding(a)}; {facts(o)}; {o['log_rep']}")
                res("H1", name, True, f"{facts(o)}; host ends without a building; {o['log_rep'][-80:]}")
            else:
                alt = None
                for obj in ALT:
                    try:
                        preview(a, obj)
                        alt = obj
                        break
                    except Blocked:
                        continue
                if alt is None:
                    raise Blocked(f"host can select none of {ALT} for the select variant")
                host_ready()
                o, gid = run("select", f" param {alt}")
                end = until(lambda: holding(a) == alt, 3, .2)
                check(end, f"deferred select {alt}: host holds {holding(a)}; {facts(o)}; {o['log_rep']}")
                res("H1", name, True, f"{facts(o)}; host ends holding {alt}; {o['log_rep'][-80:]}")
        except Blocked as ex:
            res("H1", name, False, "[BLOCKED] " + str(ex))
        except Exception as ex:
            res("H1", name, False, f"{type(ex).__name__}: {ex}")
        finally:
            clean(a, b)


# ---------------------------------------------------------------- H2: world change / connection change

def queue_guest_house(a, b):
    """Host holds new guest replays (bldhold on); the guest clicks a house at a new spot B. Returns (B, mark)."""
    preview(b, HOUSE)
    pb = spot(b, "B", centre(b), HOUSE, gap=HGAP)
    USED.append(pb)
    check(c(a, "bldhold on").get("hold") is True, "bldhold on")
    m = Mark()
    c(b, "cmd ConstructionBuildCommand late")
    q = until(lambda: (d if (d := defer_state(a))["builds"] >= 1 else None), 8, .1)
    if not q:
        raise AssertionError(f"guest building not queued on the host under bldhold: {defer_state(a)}; guest sent "
                             f"{len(m.since('B', 'guest -> host build:'))}; built {len(m.since('A', 'host built guest building '))}")
    return pb, m


def load_target(a, b):
    """A save the host can load: SAVE if it is a named save, else a 'sesstest...' save made now (fsession67)."""
    if SAVE in save_names(a):
        return SAVE
    if TEST_SAVE and TEST_SAVE[0] in save_names(a):
        return TEST_SAVE[0]
    name = "sesstest" + time.strftime("%H%M%S")
    r1 = call(b, f"sesssave {name}")  # like fsession67 #9: the guest's save is written by the host
    if not until(lambda: name in save_names(a), 40, 2):
        r2 = call(a, f"sesssave {name}")
        if not until(lambda: name in save_names(a), 30, 2):
            raise Blocked(f"no loadable save: '{SAVE}' is not a named save and sesssave gave B {str(r1)[:80]} A {str(r2)[:80]}")
    TEST_SAVE[:] = [name]
    time.sleep(3)
    return name


def reload_world(a, b, target, m):
    """fsession67 'load' stage: the host loads target, the guest follows."""
    print(f"A load {target}:", call(a, f"load {target}"), flush=True)
    hl = m.wait("A", r"host loads another save: guest told", 60)
    gl = m.wait("B", r"host is loading another save", 60)
    ok = both_in_game(a, b, 300)
    gj = m.wait("B", r"join: loading the host's save", 90)
    gd = m.wait("B", r"join: loaded, continuing", 90)
    ok = both_in_game(a, b, 300) and ok
    check(ok and hl and gl and gj and gd, f"world change did not finish: host told {bool(hl)}, guest heard {bool(gl)}, "
                                           f"guest loading {bool(gj)}, loaded {bool(gd)}, A {st(a)} B {st(b)}")
    settled(a, b)


def after_world_change(a, b, m, pb, d0, g0, freeze):
    """Assertions of proposal 5b steps 3 and 4. Returns the detail text."""
    def clean_host():
        d = defer_state(a)
        return d if (d["worldDrops"] > d0["worldDrops"] and d["builds"] == d["walls"] == d["pending"] == 0 and d["saved"] == -1
                     and not d["override"] and not d["wallReplaying"] and not d["hold"] and not d["freeze"]
                     and not d["replayRunning"] and d["waiting"] == 0) else None
    d1 = until(clean_host, 10, .5)
    if not d1:
        d = defer_state(a)
        raise AssertionError("stale state on the host after the world change: " + str({x: d[x] for x in (
            "worldDrops", "builds", "walls", "pending", "saved", "override", "wallReplaying", "hold", "freeze", "replayRunning",
            "waiting", "worldSeq", "lastDrop")}) + f" (worldDrops before {d0['worldDrops']})")
    # h12b: was 'worldSeq changed'. The game keeps its World across a load (worldSeq 0 before and after in h12a4),
    # so the check is now the reviewer's expectation: exactly one world change per load (worldGen +1)
    check(d1["worldGen"] == d0["worldGen"] + 1, f"world changes for this load: {d1['worldGen'] - d0['worldGen']} "
          f"(worldGen {d0['worldGen']}->{d1['worldGen']}, seq {d0['worldSeq']}->{d1['worldSeq']}, loadGen {d0.get('loadGen')}->{d1.get('loadGen')})")
    drop = m.since("A", "world change: dropped stale guest state")
    check(drop, "no log 'world change: dropped stale guest state' on the host")
    if freeze:
        stale = m.since("A", "world change: dropped stale build replay")
        check(stale and "guest building True" in stale[-1], f"no log 'world change: dropped stale build replay (guest building True..': {stale}")
    else:
        n = re.search(r"builds (\d+)", drop[-1])
        check(n and int(n.group(1)) >= 1, f"the drop line does not count the queued guest building: {drop[-1][-200:]}")
    # with the fix this changes nothing; without it the held building would now be replayed in the new world
    c(a, "bldhold off")
    time.sleep(5)
    built = m.since("A", "host built guest building ")
    check(not built, f"old guest building replayed in the new world: {built[-1][-160:] if built else ''}")
    for d, n in ((a, "host"), (b, "guest")):
        hs = near(d, pb)
        check(not hs, f"house of the old world's click at B {pb} on the {n}: {[xz(h) for h in hs]}")
    d2 = defer_state(a)
    check(d2["builds"] == 0 and not d2["replayRunning"] and not d2["override"], f"host state after bldhold off: {d2}")
    def clean_guest():
        g = defer_state(b)
        return g if g["pending"] == 0 and g["saved"] == -1 and not g["override"] else None
    g1 = until(clean_guest, 10, .5)
    check(g1, f"stale state on the guest: {({x: defer_state(b)[x] for x in ('pending', 'saved', 'override', 'worldDrops')})}")
    sel = call(a, "usel").get("count")
    return (f"host worldDrops {d0['worldDrops']}->{d1['worldDrops']}, worldGen {d0['worldGen']}->{d1['worldGen']}, "
            f"seq {d0['worldSeq']}->{d1['worldSeq']}, stale inbox drops "
            f"{d1['staleDropped'] - d0['staleDropped']}, guest worldDrops {g0['worldDrops']}->{g1['worldDrops']}, host selection {sel}; "
            f"{drop[-1][-230:]}")


def stage_worldchg(a, b, opts):
    lines = [x for x in opts if x in ("hold", "freeze")] or ["hold", "freeze"]
    c(a, "res 5000")
    for line in lines:
        name = f"worldchg {line}"
        try:
            settled(a, b, 60)
            target = load_target(a, b)
            d0, g0 = defer_state(a), defer_state(b)
            if line == "hold":
                pb, m = queue_guest_house(a, b)
            else:
                # freeze: let the queued replay start, then stop it where it is (a replay lasts only a few frames)
                pb = m = None
                for attempt in range(1, 5):
                    pb, m = queue_guest_house(a, b)
                    call(a, "bldhold off")
                    call(a, "bldhold freeze")
                    time.sleep(.3)
                    d = defer_state(a)
                    if d["replayRunning"] and d["freeze"]:
                        print(f"worldchg freeze: replay frozen at attempt {attempt}: {({x: d[x] for x in ('builds', 'override', 'wallReplaying', 'frame', 'replayStartFrame')})}", flush=True)
                        break
                    print(f"worldchg freeze: attempt {attempt} missed the replay ({({x: d[x] for x in ('replayRunning', 'freeze', 'builds')})})", flush=True)
                    call(a, "bldhold off")
                    time.sleep(2)
                    leave(b)
                    pb = None
                if pb is None:
                    raise Blocked("bldhold freeze never caught a running replay in 4 attempts (off -> freeze takes too many frames)")
                time.sleep(1)
                d = defer_state(a)
                check(d["replayRunning"] and not m.since("A", "host built guest building "), f"frozen replay went on: {d}")
            reload_world(a, b, target, m)
            res("H2", name, True, f"load '{target}': " + after_world_change(a, b, m, pb, d0, g0, line == "freeze"))
        except Blocked as ex:
            res("H2", name, False, "[BLOCKED] " + str(ex))
        except Exception as ex:
            res("H2", name, False, f"{type(ex).__name__}: {ex}")
        finally:
            clean(a, b)


def stage_connchg(a, b, opts):
    name = "connchg"
    dropped = False
    try:
        settled(a, b, 60)
        c(a, "res 5000")
        d0 = defer_state(a)
        c0 = ss(b).get("connection", -1)
        pb, m = queue_guest_house(a, b)
        r = call(b, "sessdrop")
        print("B sessdrop:", r, flush=True)
        if not r.get("ok"):
            raise Blocked(f"sessdrop: {str(r)[:120]}")
        dropped = True
        lost = m.wait("B", r"lost host connection|receive stopped", 15)
        back = m.wait("B", r"connected to host", 30)
        hc = m.wait("A", r"guest connected", 30)
        check(lost and back and hc, f"no reconnect: guest lost {bool(lost)}, guest back {bool(back)}, host saw it {bool(hc)}")
        d1 = until(lambda: (d if (d := defer_state(a))["conn"] != d0["conn"] else None), 30, .5)
        check(d1, f"the host's connection number did not change: {defer_state(a)['conn']}")
        time.sleep(1)
        d1 = defer_state(a)
        log = m.since("A", "connection change: dropped queued input of the old connection")
        none = m.since("A", r"connection change .*: no queued input of the old connection")
        problems = []
        if d1["connDrops"] <= d0["connDrops"]:
            problems.append(f"connDrops {d0['connDrops']}->{d1['connDrops']}")
        if d1["builds"] != 0:
            problems.append(f"builds {d1['builds']} still queued")
        if not log:
            problems.append("no log 'connection change: dropped queued input of the old connection'" + (f" (but: {none[-1][-90:]})" if none else ""))
        # the hold does not end at a connection change: release it; without the fix the old building is replayed now
        c(a, "bldhold off")
        time.sleep(5)
        built = m.since("A", "host built guest building ")
        if built:
            problems.append(f"old connection's building replayed: {built[-1][-140:]}")
        hs = near(a, pb)
        if hs:
            problems.append(f"house at B {pb} on the host: {[xz(h) for h in hs]}")
        check(not problems, "; ".join(problems) + f"; host {({x: d1[x] for x in ('conn', 'connDrops', 'builds', 'pending', 'worldDrops', 'lastDrop')})}")
        settled(a, b)
        c1 = ss(b).get("connection", -1)
        hs = near(b, pb)
        check(not hs, f"house at B {pb} on the guest after the rejoin: {[xz(h) for h in hs]}")
        d2 = defer_state(a)
        res("H2", name, True, f"guest connection {c0}->{c1}, host conn {d0['conn']}->{d2['conn']}, connDrops {d0['connDrops']}->{d2['connDrops']}, "
                              f"host worldDrops {d0['worldDrops']}->{d2['worldDrops']}; {log[-1][-170:]}")
    except Blocked as ex:
        res("H2", name, False, "[BLOCKED] " + str(ex))
    except Exception as ex:
        res("H2", name, False, f"{type(ex).__name__}: {ex}")
    finally:
        clean(a, b)
        if dropped:
            try:
                settled(a, b)
            except Exception as ex:
                print("connchg: guest NOT settled after the drop:", ex, flush=True)


def worlds(tag, a, b):
    """h12a: how often ReplaySession.Check saw a new world / connection (review question: is Check ever called with a
    world other than the game world? Then worldGen would grow without a load)."""
    out = []
    for d, n in ((a, "A"), (b, "B")):
        r = call(d, "blddefer")
        out.append(f"{n} " + str({x: r.get(x) for x in ("worldGen", "loadGen", "worldDrops", "worldSeq", "conn", "connDrops")}))
    print(f"worlds {tag}: " + "; ".join(out), flush=True)


RUN = {"defer": stage_defer, "deferwall": stage_deferwall, "deferrot": stage_deferrot, "worldchg": stage_worldchg, "connchg": stage_connchg}


def main():
    want = {}
    for item in ([] if ARG in ("", "x", "all") else [s.strip() for s in ARG.split(",") if s.strip()]):
        stage, _, opt = item.partition(":")
        if stage not in STAGES:
            raise SystemExit(f"stages: {', '.join(STAGES)} (got '{stage}')")
        want[stage] = [x for x in opt.split("+") if x]
    if not want:
        want = {s: [] for s in STAGES}
    a, b, joined = start(SAVE)
    if not joined:
        res(0, "join", False)
        finish("remaining stages not run")
    missing = require_ops(a, b)
    if missing:
        for stage in STAGES:
            if stage in want:
                res(ROW[stage], stage, False, "[BLOCKED] " + missing)
        finish("H12 test ops missing: no stage run (this is not a PASS)")
    try:
        settled(a, b, 120)
    except Exception as ex:
        print("guest not settled before the first stage:", ex, flush=True)
    worlds("start", a, b)
    try:
        for stage in STAGES:
            if stage not in want:
                continue
            if call(a, "ping").get("dead") or call(b, "ping").get("dead"):
                res(ROW[stage], stage, False, "a copy stopped answering (crash or quit)")
                continue
            print(f"---- {stage} {want[stage] or ''}", flush=True)
            try:
                RUN[stage](a, b, want[stage])
            except Blocked as ex:
                res(ROW[stage], stage, False, "[BLOCKED] " + str(ex))
            except Exception as ex:
                res(ROW[stage], stage, False, f"{type(ex).__name__}: {ex}")
            if not (ingame(a) and ingame(b)):
                print(f"after {stage}: A {st(a)} B {st(b)}", flush=True)
            worlds(f"after {stage}", a, b)
    finally:
        for d in (a, b):
            if TEST_SAVE and not call(d, "ping").get("dead") and TEST_SAVE[0] in save_names(d):
                print("cleanup:", call(d, f"sessdelsave {TEST_SAVE[0]}"), flush=True)
    finish()


if __name__ == "__main__":
    main()
