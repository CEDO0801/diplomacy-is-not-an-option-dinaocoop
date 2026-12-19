"""0.4.0 acceptance with two copies (host A, guest B, local TCP): the GUEST builds (house, barracks, farm, wall),
trains a unit, casts a spell and starts a research through the mod's own paths (ground point via the mod's ground
override, the game command entities like a click). Host results are compared with the guest's mirror; at the end a
paused unit census and economy compare. Usage: accept67.py <save> [stages]  (stages: scan,build,hostbuild,circle,train,farm,wall,tower,waves,spell,research,ui)"""
import math
import re
import sys
import time

import sync_check
from pair67 import call, economy, st, start

SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"
STAGES = (sys.argv[2] if len(sys.argv) > 2 else "build,train,farm,wall,spell,research").split(",")
LOGS = {"A": "D:/coop-test/dinao-u67/A-rel/BepInEx/dinao_coop.log", "B": "D:/coop-test/dinao-u67/B-rel/BepInEx/dinao_coop.log"}
results = []


def res(name, ok, info=""):
    results.append((name, ok, info))
    print(f"[{name}] {'PASS' if ok is True else 'FAIL' if ok is False else 'INFO'} {info}", flush=True)


def logtail(side, pat, n=3):
    try:
        lines = [l.strip()[19:230] for l in open(LOGS[side], encoding="utf-8", errors="replace") if re.search(pat, l)]
    except OSError:
        return []
    return lines[-n:]


def ids(d, typ, obj=None):
    q = f"find {typ} 3000" + (f" obj {obj}" if obj is not None else "") + " not CurrentBuildingForConstruction"
    r = call(d, q)
    return set(r.get("ids", "").split()) if r.get("ok") else set()


def pos(d, e):
    r = call(d, f"pos {e}")
    return (r["x"], r["z"]) if r.get("ok") else None


def fast_until_built(limit=120):
    call(a, "timecmd 5")
    t = time.time()
    while time.time() - t < limit:
        time.sleep(3)
        if call(a, "find InConstruction 5").get("count", 1) == 0:
            break
    call(a, "timecmd 3")
    time.sleep(3)
    return call(a, "find InConstruction 5").get("count")


def leave_build_mode(d=None):
    d = d or b
    for _ in range(2):
        call(d, "cmd ConstructionCancelCommand late")
        time.sleep(0.4)
    call(d, "ground off")


WALL = []  # new wall pieces (guest ids) from the wall stage
GOOD = []  # house spots the game allowed in the scan stage (guest and host), used first


def spots(cx, cz):
    for g in list(GOOD):
        yield g
    for r in (14, 20, 26, 32):
        for k in range(8):
            ang = k * math.pi / 4 + r * 0.1
            yield cx + r * math.cos(ang), cz + r * math.sin(ang)


def vec(s):
    """A vector as the test api prints it, 'float3(60f, 0f, -45f)' (buildinfo ground/preview) -> (60.0, 0.0, -45.0);
    None for 'none' or a missing field."""
    m = re.search(r"\(([^()]*)\)", str(s or ""))
    if not m:
        return None
    try:
        return tuple(float(p.strip().rstrip("f").replace(",", ".")) for p in m.group(1).split(", "))
    except ValueError:
        return None


def farm_state(d=None):
    """The farm being placed, from the test api's "pbuild farm": (farm, whole answer). farm is {} outside farm mode;
    farm["placingFields"] is True once the farm itself is set and the cursor carries a field (TestApiParity.Build)."""
    r = call(d or b, "pbuild farm")
    return (r.get("farm") or {}) if r.get("ok") else {}, r


def guest_build(obj, cx, cz, tries=24, d=None):
    """Guest (or d = a: the host) selects obj, points at a spot and clicks; returns (host new ids, guest new ids, spot)."""
    d = d or b
    ha, hb = ids(a, "BuildingBase", obj), ids(b, "BuildingBase", obj)
    for i, (x, z) in enumerate(spots(cx, cz)):
        if i >= tries:
            break
        call(d, f"cmd ConstructionSelectCommand param {obj}")
        time.sleep(0.8)
        call(d, f"ground {x:.2f} {z:.2f}")
        if d is a:
            # host: its preview stayed at the map corner in a fresh sandbox (sbn2), so move it like the host replay does
            call(d, f"cmd ConstructionMoveCommand pos {x:.2f} {z:.2f} late")
        time.sleep(0.6)
        if i < 4 or i % 6 == 0:
            print(f"  try {i} at {x:.1f} {z:.1f} {'host' if d is a else 'guest'} buildinfo:", call(d, "buildinfo"))
        call(d, "cmd ConstructionBuildCommand late")
        time.sleep(2.0)
        na = ids(a, "BuildingBase", obj) - ha
        if na:
            if (x, z) in GOOD:
                GOOD.remove((x, z))
            leave_build_mode(d)
            time.sleep(2.5)
            return na, ids(b, "BuildingBase", obj) - hb, (x, z)
    leave_build_mode(d)
    return set(), ids(b, "BuildingBase", obj) - hb, None


a, b, joined = start(SAVE)
res("join", joined)
if not joined:
    sys.exit(1)
time.sleep(8)
call(a, "frames"); call(b, "frames")
print("host res:", call(a, "res 5000"))
time.sleep(1.5)
blds = list(ids(a, "BuildingBase"))
pts = [p for p in (pos(a, e) for e in blds[:60]) if p]
cx = sorted(p[0] for p in pts)[len(pts) // 2] if pts else 0.0
cz = sorted(p[1] for p in pts)[len(pts) // 2] if pts else 0.0
print(f"buildings {len(blds)}, building median {cx:.1f} {cz:.1f}")
cg = call(b, "buildinfo").get("camground")
if cg:  # the start view is the player's own town and lies outside the fog
    cx, cz = (float(v.replace(",", ".")) for v in cg.split())
print(f"centre (guest camera) {cx:.1f} {cz:.1f}")

if "scan" in STAGES:
    # where may a house stand? guest and host both judge a grid around the centre
    for who, d in (("guest", b), ("host", a)):
        call(d, "cmd ConstructionSelectCommand param 91"); time.sleep(0.8)
        good = []
        for gx in range(-40, 41, 10):
            for gz in range(-40, 41, 10):
                call(d, f"ground {cx+gx:.1f} {cz+gz:.1f}"); time.sleep(0.35)
                bi = call(d, "buildinfo")
                if bi.get("allowed") == "True":
                    good.append((cx + gx, cz + gz))
        print(f"scan {who}: {len(good)} of 81 allowed: {good[:12]}; last {bi}")
        if who == "guest":
            GOOD[:] = good
        else:
            GOOD[:] = [g for g in GOOD if g in good]
        call(d, "cmd ConstructionCancelCommand late"); call(d, "ground off"); time.sleep(1)

if "build" in STAGES:
    na, nb, spot = guest_build(91, cx, cz)
    res("build house (guest)", bool(na) and len(na) == len(nb), f"host new {sorted(na)} guest new {sorted(nb)} at {spot}; "
        + " | ".join(logtail("B", r"guest -> host build|build click", 2)))
    left = fast_until_built()
    ba = ids(a, "BuildingBase", 91); bb = ids(b, "BuildingBase", 91)
    res("house finished, counts equal", left == 0 and len(ba) == len(bb), f"in construction left {left}; houses host {len(ba)} guest {len(bb)}")

if "hostbuild" in STAGES:
    na, nb, spot = guest_build(91, cx, cz, d=a)
    res("build house (host) -> on the guest", bool(na) and len(na) == len(nb), f"host new {sorted(na)} guest new {sorted(nb)} at {spot}")
    left = fast_until_built()
    ba = ids(a, "BuildingBase", 91); bb = ids(b, "BuildingBase", 91)
    res("host house finished, counts equal", left == 0 and len(ba) == len(bb), f"in construction left {left}; houses host {len(ba)} guest {len(bb)}")

if "train" in STAGES:
    na, nb, spot = guest_build(113, cx, cz)
    res("build barracks (guest)", bool(na) and bool(nb), f"host {sorted(na)} guest {sorted(nb)}")
    if na and nb:
        fast_until_built()
        ha, hb = sorted(na)[0], sorted(nb)[0]
        print("  barracks comps guest:", call(b, f"comps {hb}").get("comps", "")[:300])
        call(b, f"tag {hb} + Selected")
        time.sleep(1.5)
        call(b, "cmd UnitTrainCommand param 66 late")
        time.sleep(3)
        qa, qb = call(a, f"queue {ha}"), call(b, f"queue {hb}")
        host_refuses = False  # z14w (series87 fr15): owner save without a free citizen refuses training on both sides
        if qa.get("count", 0) < 1:
            # control: does the game let the HOST train in a barracks the HOST built itself?
            print("  trainer type host/guest (guest's barracks):", call(a, f"trainer {ha}"), call(b, f"trainer {hb}"))
            ha0, hb0 = ha, hb
            na2, nb2, _ = guest_build(113, cx, cz, d=a)
            if na2 and nb2:
                fast_until_built()
                ha, hb = sorted(na2)[0], sorted(nb2)[0]
                print("  trainer type host/guest (host's barracks):", call(a, f"trainer {ha}"), call(b, f"trainer {hb}"))
            call(a, f"tag {ha} + Selected"); time.sleep(1.5)
            call(a, "cmd UnitTrainCommand param 66 late"); time.sleep(3)
            qa2, qb2 = call(a, f"queue {ha}"), call(b, f"queue {hb}")
            call(a, f"tag {ha} - Selected")
            ha, hb = ha0, hb0
            if qa2.get("count", 0) < 1:
                res("train unit (game refuses training on the host too: no free citizen or unit locked)", None, f"host {qa2} guest {qb2}")
                host_refuses = True
            else:
                res("train unit (host control) -> on the guest", qa2.get("count") == qb2.get("count"), f"host {qa2} guest {qb2}")
        res("train unit (guest)" + (" (blocked: game refuses training on the host too)" if host_refuses and qb.get("count", 0) < 1 else ""),
            None if host_refuses and qb.get("count", 0) < 1 else (qa.get("count", 0) >= 1 and qa.get("count") == qb.get("count")),
            f"queue host {qa.get('queue', qa.get('error'))} guest {qb.get('queue', qb.get('error'))}; "
            + " | ".join(logtail("A", r"UnitTrainCommand", 1) + logtail("B", r"train queue", 2)))
        call(b, f"tag {hb} - Selected")
        call(a, "timecmd 5"); time.sleep(20); call(a, "timecmd 3"); time.sleep(3)
        qa, qb = call(a, f"queue {ha}"), call(b, f"queue {hb}")
        qn = lambda q: q.get("count", 0 if "no training buffer" in str(q.get("error", "")) else None)
        res("train queue after fast time", qn(qa) is not None and qn(qa) == qn(qb), f"host {qn(qa)} guest {qn(qb)} ({qa.get('error', '')} {qb.get('error', '')})")

if "farm" in STAGES:
    fa, fb = ids(a, "BuildingBase"), ids(b, "BuildingBase")
    placed = None
    # a farm needs a larger free area than a house: point at a grid around the camera centre and
    # click only where the game's own check says allowed (sbn3/sbn4 clicked on "allowed False" spots)
    farm_spots = list(spots(cx, cz)) + [(cx + dx, cz + dz) for r in range(6, 46, 5) for dx, dz in
                                         ((r, 0), (-r, 0), (0, r), (0, -r), (r, r), (-r, -r), (r, -r), (-r, r))]
    sent0 = len(logtail("B", r"guest -> host farm", 100000))

    def farm_sent():
        return len(logtail("B", r"guest -> host farm", 100000)) > sent0

    call(b, "cmd ConstructionSelectCommand param 89"); time.sleep(0.8)
    tried = 0
    fs, raw = {}, {}
    for fi, (x, z) in enumerate(farm_spots):
        if tried >= 6:
            break
        call(b, f"ground {x:.2f} {z:.2f}"); time.sleep(0.5)
        bi = call(b, "buildinfo")
        if str(bi.get("allowed")) != "True":
            if fi % 10 == 0:
                print(f"  farm spot {fi} at {x:.1f} {z:.1f} not allowed:", bi)
            continue
        tried += 1
        print(f"  farm try {fi} at {x:.1f} {z:.1f} buildinfo:", bi)
        call(b, "cmd ConstructionBuildCommand late")
        # fr12: the farm click runs locally and the mod writes "guest -> host farm" only after the last field, so no
        # building 89 and no log line exist yet. The start shows as the game's field mode: "pbuild farm" on the guest
        # answers farm.placingFields (the cursor is no longer the farm itself), as fparity67.farm() waits for it
        for _ in range(10):
            time.sleep(0.3)
            fs, raw = farm_state()
            if fs.get("placingFields"):
                break
        if fs.get("placingFields") or farm_sent() or ids(b, "BuildingBase", 89) - fb:
            placed = (x, z)
            print(f"  farm set at {x:.1f} {z:.1f}, field mode: {fs}")
            break
        print(f"  farm try {fi}: no field mode after the click, pbuild farm:", raw)
        call(b, "cmd ConstructionSelectCommand param 89"); time.sleep(0.8)
    clicks = fields = 0
    if placed and not farm_sent():
        # fields: only on points the game allows (as fparity67.spot()), in rings around the farm the game placed
        anchor = fs.get("anchor") or {}
        ax, az = anchor.get("x", placed[0]), anchor.get("z", placed[1])
        used = set()  # preview points already clicked
        for x, z in [(ax + r * math.cos(k * math.pi / 4), az + r * math.sin(k * math.pi / 4))
                     for r in range(4, 26, 2) for k in range(8)]:  # parity5: 5/8/11 m were all blocked
            if clicks >= 16:
                break
            call(b, f"ground {x:.2f} {z:.2f}"); time.sleep(0.5)
            bi = call(b, "buildinfo")
            pv = vec(bi.get("preview"))
            if str(bi.get("allowed")) != "True" or str(bi.get("resources")) != "True" or pv in used:
                continue
            used.add(pv)
            n0 = len(fs.get("fields") or [])
            print(f"  field {n0 + 1} at {x:.1f} {z:.1f}, preview {bi.get('preview')}")
            call(b, "cmd ConstructionBuildCommand late"); clicks += 1
            for _ in range(8):
                time.sleep(0.25)
                fs, raw = farm_state()
                if len(fs.get("fields") or []) != n0 or not fs.get("placingFields"):
                    break
            fields = max(fields, len(fs.get("fields") or []))
            if farm_sent():  # the last field: the mod sent farm and fields to the host and left build mode
                break
            if not fs.get("placingFields"):
                print("  field mode ended without a send, pbuild farm:", raw)
                break
    time.sleep(3)
    leave_build_mode()
    fast_until_built()
    time.sleep(3)
    na, nb = ids(a, "BuildingBase") - fa, ids(b, "BuildingBase") - fb
    res("farm with fields (guest)", len(na) >= 2 and len(na) == len(nb),
        f"start {placed}, clicks {clicks}, fields seen {fields}, sent {farm_sent()}, host new {len(na)} guest new {len(nb)}; "
        + " | ".join(logtail("B", r"guest farm|guest -> host farm", 2)))

if "farmkill" in STAGES:
    # 0.2.7 #1: the guest crashed when the host destroyed a farm the guest had built (FarmFieldElement missing)
    fa89 = sorted(ids(a, "BuildingBase", 89))
    if not fa89:
        res("host destroys guest farm", False, "no farm on the host (run the farm stage first)")
    else:
        f = fa89[-1]
        before_a, before_b = len(ids(a, "BuildingBase")), len(ids(b, "BuildingBase"))
        call(a, f"tag {f} + Selected"); time.sleep(0.6)
        call(a, "cmd BuildingDestroyCommand late"); time.sleep(1.5)
        call(a, f"tag {f} - Selected")
        time.sleep(8)
        alive = bool(call(b, "frames").get("ok"))
        after_a, after_b = len(ids(a, "BuildingBase")), len(ids(b, "BuildingBase"))
        res("host destroys guest farm, guest lives", alive and f not in ids(a, "BuildingBase", 89) and after_a == after_b,
            f"farm {f}; buildings host {before_a}->{after_a} guest {before_b}->{after_b}; guest alive {alive}")

if "wall" in STAGES:
    sa, sb = ids(a, "SectionBuilding"), ids(b, "SectionBuilding")
    pairs = [g for g in GOOD if (g[0] + 10, g[1]) in GOOD]
    far = [g for g in pairs if (g[0] + 20, g[1]) in GOOD]
    x0, z0 = (far or pairs)[-1] if pairs else (cx + 30, cz - 30)
    print(f"  wall from {x0} {z0}")

    def guest_wall(length):
        """The guest draws a wall line from x0 along +x and finishes it; returns the length drawn. fr12: the 10 m line
        gave the tower stage too few places, so 20 m is tried first; if the game does not allow that end, back to 10."""
        call(b, "cmd ConstructionSelectCommand param 171"); time.sleep(0.8)
        call(b, f"ground {x0:.2f} {z0:.2f}"); time.sleep(0.5)
        call(b, "cmd ConstructionBuildCommand late"); time.sleep(0.8)
        for s in range(1, length // 2 + 1):
            call(b, f"ground {x0 + 2 * s:.2f} {z0:.2f}"); time.sleep(0.15)
        if length > 10:
            time.sleep(0.5)
            bi = call(b, "buildinfo")
            if str(bi.get("allowed")) != "True":
                print(f"  wall end at +{length} not allowed, back to +10:", bi)
                for s in range(length // 2 - 1, 4, -1):
                    call(b, f"ground {x0 + 2 * s:.2f} {z0:.2f}"); time.sleep(0.15)
                length = 10
        call(b, "cmd ConstructionBuildCommand late"); time.sleep(0.15)
        call(b, "cmd ConstructionBuildCommand late"); time.sleep(3)
        leave_build_mode(); time.sleep(2)
        return length

    wall_len = guest_wall(20)
    na, nb = ids(a, "SectionBuilding") - sa, ids(b, "SectionBuilding") - sb
    note = ""
    if not na and wall_len > 10:
        # the earlier runs' line (10 m) as the fallback, so the longer line cannot cost the wall check
        note = f" (the {wall_len} m line built nothing: " + " | ".join(logtail("B", r"wall|refused", 2)) + ")"
        print("  no wall from the long line, once more with 10 m" + note)
        wall_len = guest_wall(10)
        na, nb = ids(a, "SectionBuilding") - sa, ids(b, "SectionBuilding") - sb
    res("wall (guest)", bool(na) and len(na) == len(nb), f"length {wall_len}{note}, host new {len(na)} guest new {len(nb)}; " + " | ".join(logtail("B", r"wall", 2)))
    WALL[:] = sorted(nb)

if "tower" in STAGES:
    TOWERS = (108, 109, 110, 123)
    def towers(d):
        return set().union(*(ids(d, "BuildingBase", t) for t in TOWERS))
    fast_until_built()
    t0a, t0b = towers(a), towers(b)
    na, nb, spot = guest_build(108, cx, cz)
    fast_until_built()
    ta, tb = towers(a) - t0a, towers(b) - t0b
    res("tower open ground (guest)", bool(na) and len(ta) == len(tb), f"host new {len(ta)} guest new {len(tb)} at {spot}; " + " | ".join(logtail("B", r"guest -> host build", 1)))
    # fr12: only the first wall piece with a position was tried (the line's end, 57.5 -47.5); all four clicks fell on
    # the same grid point (60,-45), which the game did not allow. Now every piece in turn, the cursor on the wall
    # line; buildinfo's "preview" is the grid point the tower snaps to, each grid point is judged once and clicked
    # only where the game says allowed.
    pieces = sorted({p for p in (pos(b, e) for e in WALL) if p})
    if pieces:
        t1a, t1b = towers(a), towers(b)
        grid = {}  # grid point (x, z) -> allowed
        piece = at = None
        clicks = 0
        call(b, "cmd ConstructionSelectCommand param 108"); time.sleep(0.8)
        for px, pz in pieces:
            for dx in (0.0, -1.5, 1.5):  # along the line (the wall stage draws along x): the grid points next to the piece
                call(b, f"ground {px + dx:.2f} {pz:.2f}"); time.sleep(0.8)
                bi = call(b, "buildinfo")
                pv = vec(bi.get("preview"))
                if not pv or len(pv) != 3 or bi.get("obj") != 108:
                    # no tower preview (build mode lost): choose the tower again and look once more
                    call(b, "cmd ConstructionSelectCommand param 108"); time.sleep(0.8)
                    call(b, f"ground {px + dx:.2f} {pz:.2f}"); time.sleep(0.8)
                    bi = call(b, "buildinfo")
                    pv = vec(bi.get("preview"))
                    if not pv or len(pv) != 3:
                        print(f"  tower on wall: no preview at {px + dx:.1f} {pz:.1f}:", bi)
                        continue
                gp = (pv[0], pv[2])
                if gp in grid:
                    continue
                grid[gp] = str(bi.get("allowed")) == "True"
                print(f"  tower on wall piece {(px, pz)} dx {dx}: grid point {gp} allowed {grid[gp]}:", bi)
                if not grid[gp]:
                    continue
                call(b, "cmd ConstructionBuildCommand late"); time.sleep(2.0); clicks += 1
                if towers(a) - t1a:
                    piece, at = (px, pz), gp
                    break
                call(b, "cmd ConstructionSelectCommand param 108"); time.sleep(0.8)
            if piece:
                break
        leave_build_mode(); time.sleep(2.5)
        if not any(grid.values()):
            res("tower on the wall (guest)", None, f"kein erlaubter Turmplatz auf der Mauer: pieces {pieces}, grid points {sorted(grid)}")
        else:
            fast_until_built()
            ta, tb = towers(a) - t1a, towers(b) - t1b
            res("tower on the wall (guest)", bool(ta) and len(ta) == len(tb),
                f"piece {piece}, grid point {at}, allowed {sorted(g for g, ok in grid.items() if ok)}, clicks {clicks}, host new {len(ta)} guest new {len(tb)}; "
                + " | ".join(logtail("A", r"tower|Tower", 2)))
    else:
        res("tower on the wall (guest)", None, "no wall piece from the wall stage")

if "waves" in STAGES:
    # a real wave: endless maps (SAVE "endless:<id>") send them by themselves; a mission with a wave table gets its next
    # wave brought forward. The bot does not defend: own buildings are fortified every 20 s (test api "fortify").
    print("fortify:", call(a, "fortify 1000000"))
    wt = call(a, "wavetable"); print("wave table host:", wt.get("n"), wt.get("active"), str(wt.get("list", ""))[:160])
    print("wave table guest:", str(call(b, "wavetable").get("list", ""))[:160])
    if wt.get("n") and "wavewrite" in STAGES:
        # diagnostic: write wave 1 back unchanged (read-modify-write of the game's wave array, as the guest's wave sync does)
        w1 = wt["list"].split()[1].rsplit(":", 1)[1]
        print("waveset same:", str(call(a, f"waveset 1 {w1.split('/')[0]} {w1.split('/')[1]}").get("list", ""))[:120])
    if not wt.get("n") or "sbwave" in STAGES:
        # sandbox: no wave table; the host uses the game's attacks panel (load preset 0, spawn the next wave)
        print("sbwave state host:", call(a, "sbwave state"))
        print("sbwave preset host:", call(a, "sbwave preset 0"))
        time.sleep(2)
        print("sbwave spawn host:", call(a, "sbwave spawn"))
        print("sbwave state guest:", call(b, "sbwave state"))
        time.sleep(20); print("sbwave state host +20 s:", call(a, "sbwave state"))
        wt = call(a, "wavetable"); print("wave table host after sbwave:", wt.get("n"), str(wt.get("list", ""))[:160])
    call(a, "timecmd 5")
    fails, n, emax, mk = [], 0, (0, 0), {"a": 0, "b": 0}
    e0 = (call(a, "find Enemy 3000").get("count", 0), call(b, "find Enemy 3000").get("count", 0))
    t = time.time()
    while time.time() - t < 300:
        for _ in range(10):
            time.sleep(2)
            ma, mb = call(a, "wavemini"), call(b, "wavemini")
            mk["a"] = max(mk["a"], ma.get("n", -1)); mk["b"] = max(mk["b"], mb.get("n", -1))
        call(a, "fortify 1000000")
        ea, eb = call(a, "find Enemy 3000").get("count", 0), call(b, "find Enemy 3000").get("count", 0)
        emax = max(emax, (ea, eb))
        ok, line, _ = sync_check.check(a, b, f"waves live {n}", exact=False, live_max=1.5)
        n += 1
        print(f"  {line} | enemies host {ea} guest {eb} | markers host {ma.get('n')} guest {mb.get('n')} t {ma.get('t')}", flush=True)
        if not ok:
            fails.append(line)
        if mk["a"] > 0 and mk["b"] > 0 and emax[0] > e0[0] + 5 and n >= 6:
            break
    call(a, "timecmd 3"); time.sleep(3)
    ea, eb = call(a, "find Enemy 3000").get("count", 0), call(b, "find Enemy 3000").get("count", 0)
    la, lb = call(a, "wavetable").get("list", ""), call(b, "wavetable").get("list", "")
    print("wave table end host: ", la[:200]); print("wave table end guest:", lb[:200])
    res("wave table equal", la == lb, f"{len(la.split())} waves")
    res("waves live checks", not fails, f"{n - len(fails)}/{n} ok" + (" | " + fails[0] if fails else ""))
    came = emax[0] > e0[0]
    res("wave came (host enemies rose)", came if came else None, f"enemies start {e0} max {emax} end host {ea} guest {eb}")
    if came:
        res("wave enemies on the guest", abs(ea - eb) <= max(3, ea // 50), f"end host {ea} guest {eb}")
    res("wave marker host/guest", (mk["b"] > 0) if mk["a"] > 0 else None, f"max markers {mk}; " + " | ".join(logtail("B", r"wave", 2)))

if "spell" in STAGES:
    ox, oz = GOOD[0] if GOOD else (cx + 20, cz)
    print("obelisk (host spawn):", call(a, f"spawn 99 {ox} {oz}")); time.sleep(6)
    print("  obelisk host/guest:", len(ids(a, "BuildingBase", 99)), len(ids(b, "BuildingBase", 99)))
    print("souls:", call(a, "res 900 Souls"))
    time.sleep(1)
    e0 = (economy(a)[0].get("CurrentSouls"), economy(b)[0].get("CurrentSouls"))
    e1 = e0
    casts = []
    names = {1: "Meteorite", 2: "Heal", 3: "Summon"}
    for ty in (3, 2, 1):
        # sbn6/lag2: aimed at cx+10, the meteor destroyed the test obelisk (cx+20 or GOOD[0]): aim well away from it
        call(b, f"ground {ox - 30:.2f} {oz - 30:.2f}"); time.sleep(0.5)
        call(b, f"cmd SpellTypeChangeCommand param {ty} late"); time.sleep(1.2)
        print(f"  spell type {ty}: guest SpellTarget", call(b, "find SpellTarget 50").get("count"))
        call(b, "cmd SpellCastCommand late"); time.sleep(4)
        e1 = (economy(a)[0].get("CurrentSouls"), economy(b)[0].get("CurrentSouls"))
        print(f"    host SpellEffect {call(a, 'find SpellEffect 50').get('count')} SummonSpell {call(a, 'find SummonSpell 50').get('count')}; souls {e1}")
        call(b, "cmd SpellCancelCommand late"); time.sleep(0.5)
        if logtail("A", rf"guest spell {names[ty]} at .*: cast", 1):
            casts.append(ty)
    call(b, "ground off")
    res("spell (guest)", casts == [3, 2, 1] and e1[0] == e1[1], f"host cast types {casts}; souls host/guest {e0} -> {e1}; " + " | ".join(logtail("A", r"[Ss]pell", 2) + logtail("B", r"[Ss]pell", 2)))

if "circle" in STAGES:
    # 0.2.6 owner bug "target circle of the guest": the own spell circle stays while aiming, the other side sees it,
    # right click (cancel) puts it away on both. Needs the obelisk + souls of the spell stage.
    if not ids(a, "BuildingBase", 99):
        ox, oz = GOOD[0] if GOOD else (cx + 20, cz)
        print("obelisk (host spawn):", call(a, f"spawn 99 {ox} {oz}")); time.sleep(6)
    call(a, "res 900 Souls"); time.sleep(1)
    # the mouse through the mod's virtual input (no ground override: with it AimView sends nothing on purpose,
    # that is the host casting for the guest)
    import json as _json
    # sp1/sp2: the game counts a test-spawned obelisk on the host with obeliskLevel 0 (guest 3) until an obelisk is
    # removed once; then it refuses the spell (no SpellTarget, activeSpellType 0). Not the mod: reported as INFO.
    lvl = {}
    for who, d in (("guest", b), ("host", a)):
        sst = call(d, "spellstate"); lvl[who] = sst.get("obeliskLevel")
        print(f"  {who} spellstate before the circle stage: {sst}; obelisks {len(ids(d, 'BuildingBase', 99))}")
    for who, d, other in (("guest", b, a), ("host", a, b)):
        if lvl.get(who) == 0:
            res(f"circle: {who}'s own circle stays while aiming", None, "the game counts the test obelisk with level 0 on this side (test spawn, sp1/sp2): no spell can be chosen, not a mod check")
            continue
        call(d, "ground off"); call(d, "vin on"); call(d, "vin mouse 220 160"); time.sleep(0.6)  # inside a small test window
        call(d, "cmd SpellTypeChangeCommand param 1 late"); time.sleep(3.5)
        own = call(d, "find SpellTarget 50").get("count", 0)
        waited = 0
        while own == 0 and "spell" in STAGES and waited < 90:
            # sbn3/sbn5: right after the spell stage the guest's Meteorite does not select (cooldown?): wait and retry
            time.sleep(10); waited += 10
            call(d, "cmd SpellTypeChangeCommand param 1 late"); time.sleep(3.5)
            own = call(d, "find SpellTarget 50").get("count", 0)
        if waited:
            print(f"  {who} circle: selected after waiting {waited} s (SpellTarget {own})")
        mine = call(d, "aim").get("own") or ""
        seen = call(other, "aim")
        res(f"circle: {who}'s own circle stays while aiming", own > 0, f"SpellTarget {own}; own {mine}" + (f"; waited {waited} s after the spell stage" if waited else ""))
        res(f"circle: the other side sees the {who}'s circle", seen.get("shown") is True, f"{seen}")
        if seen.get("shown") and mine.startswith("["):
            m = _json.loads(mine)
            res(f"circle: {who}'s circle at the same spot", abs(seen.get("x", 0) - m[1]) < 3 and abs(seen.get("z", 0) - m[2]) < 3, f"seen {seen.get('x')} {seen.get('z')} own {m}")
        m1 = _json.loads(mine) if mine.startswith("[") else None
        call(d, "vin mouse 330 230"); time.sleep(2)
        seen_b = call(other, "aim"); m2 = call(d, "aim").get("own") or ""
        if seen_b.get("shown") and m2.startswith("["):
            m = _json.loads(m2)
            moved = m1 is not None and (abs(m[1] - m1[1]) + abs(m[2] - m1[2])) > 1
            same = abs(seen_b.get("x", 0) - m[1]) < 3 and abs(seen_b.get("z", 0) - m[2]) < 3
            res(f"circle: {who}'s circle follows the mouse", same if moved else None,
                f"seen {seen_b.get('x')} {seen_b.get('z')} own {m} (before {m1})" + ("" if moved else " - own circle did not move with the virtual mouse"))
        call(d, "cmd SpellCancelCommand late"); time.sleep(3.5)
        own2 = call(d, "find SpellTarget 50").get("count", 0)
        seen2 = call(other, "aim")
        res(f"circle: right click puts the {who}'s circle away (own)", own2 == 0, f"SpellTarget {own2}")
        res(f"circle: ... and on the other side", seen2.get("shown") is False, f"{seen2}")
        call(d, "vin off"); time.sleep(1)

if "research" in STAGES:
    r0 = call(a, "research")
    print("research host", r0, "guest", call(b, "research"))
    started = None
    for rid in (1, 25, 2, 3, 4, 5):
        call(b, f"cmd RunResearchCommand param {rid} late"); time.sleep(2)
        if call(a, "research").get("cur") not in (0, -1, None):
            started = rid
            break
    time.sleep(2)
    ra, rb = call(a, "research"), call(b, "research")
    res("research start (guest)", started is not None and ra.get("cur") == rb.get("cur"), f"rid {started}; host {ra} guest {rb}")
    if started is not None:
        call(a, "timecmd 5"); time.sleep(30); call(a, "timecmd 3"); time.sleep(3)
        ra, rb = call(a, "research"), call(b, "research")
        res("research progress equal", ra.get("cur") == rb.get("cur") and abs(ra.get("prog", 0) - rb.get("prog", 0)) < 0.1 and ra.get("done") == rb.get("done"),
            f"host {ra} guest {rb}")

if "ui" in STAGES:
    # runtime input through the mod's virtual mouse (TestApi "vin"): ping by Alt+left click and short middle click on both
    # sides, no ping on a middle hold, right drag pans the camera (nothing selected, not building)
    leave_build_mode()
    call(a, "timecmd 3")

    def pings(side):
        return len(logtail(side, "ping received", 100000))

    for who, d, other in (("guest", b, "A"), ("host", a, "B")):
        call(d, "vin on"); time.sleep(0.5)
        print(f"  uistate {who}:", call(d, "uistate"))
        n = pings(other)
        call(d, "vin mouse 640 330"); time.sleep(0.4)
        u2 = call(d, "uistate"); print(f"  uistate {who} after the move:", u2)
        if u2.get("overGui"): print(f"  shot {who}:", call(d, f"shot ping-overgui-{who}"))
        call(d, "vin key down LeftAlt"); time.sleep(0.2)
        call(d, "vin down 0"); time.sleep(0.15); call(d, "vin up 0"); call(d, "vin key up LeftAlt"); time.sleep(1.2)
        res(f"ui: {who} Alt+click ping arrives", pings(other) == n + 1, f"{pings(other) - n} new")
        time.sleep(0.5)
        n = pings(other)
        call(d, "vin down 2"); time.sleep(0.1); call(d, "vin up 2"); time.sleep(1.2)
        res(f"ui: {who} short middle click pings", pings(other) == n + 1, f"{pings(other) - n} new")
        time.sleep(0.5)
        n = pings(other)
        call(d, "vin down 2"); time.sleep(0.8); call(d, "vin up 2"); time.sleep(1.2)
        res(f"ui: {who} middle hold does not ping", pings(other) == n, f"{pings(other) - n} new")
        c0 = call(d, "vin mouse 640 360")
        call(d, "vin down 1")
        for k in range(1, 16):
            call(d, f"vin mouse {640 - 16 * k} {360 - 6 * k}"); time.sleep(0.05)
        call(d, "vin up 1"); time.sleep(1.0)
        c1 = call(d, "vin")
        moved = math.hypot(c1.get("cx", 0) - c0.get("cx", 0), c1.get("cz", 0) - c0.get("cz", 0))
        res(f"ui: {who} right drag pans the camera", moved > 2, f"moved {moved:.1f} m, drag frames {c0.get('drag')}->{c1.get('drag')}")
        call(d, "vin off"); time.sleep(0.5)
    print("ping log host:", logtail("A", "ping (sent|received)", 4), "guest:", logtail("B", "ping (sent|received)", 4))

# final paused compare
call(a, "timecmd 2"); time.sleep(3)
try:
    ok, line, _ = sync_check.check(a, b, "final paused", exact=True)
except Exception as ex:  # noqa: BLE001
    ok, line = False, f"error {type(ex).__name__}: {ex}"
res("units equal (paused)", ok, line.splitlines()[0])
ea, eb = economy(a)[0], economy(b)[0]
diff = {k: (ea.get(k), eb.get(k)) for k in sorted(set(ea) | set(eb)) if ea.get(k) != eb.get(k)}
if diff:
    # diagnose: which entity holds the differing storage, and does it settle a few seconds later?
    for k in diff:
        for side, d in (("host", a), ("guest", b)):
            for e in call(d, f"find {k} 20").get("ids", "").split()[:4]:
                print(f"  {k} {side} {e}: stored {call(d, f'get {e} {k} stored')} pos {pos(d, e)} comps {call(d, f'comps {e}').get('comps', '')[:400]}")
    time.sleep(6)
    ea2, eb2 = economy(a)[0], economy(b)[0]
    print("  economy 6 s later:", {k: (ea2.get(k), eb2.get(k)) for k in diff})
res("economy equal (paused)", not diff, str(diff) if diff else " ".join(f"{k}={v}" for k, v in ea.items()))
for side, d in (("A", a), ("B", b)):
    sb = st(d)
    if sb.get("dead"):
        res(f"{side} alive", False)
call(a, "timecmd 3")
print("A frames:", call(a, "frames"))
print("B frames:", call(b, "frames"))
fails = [r for r in results if r[1] is False]
print(f"results: {sum(1 for r in results if r[1] is True)} pass, {len(fails)} fail, {sum(1 for r in results if r[1] is None)} info")
print("PASS" if not fails else "FAIL")
