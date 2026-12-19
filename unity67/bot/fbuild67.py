"""0.4.1 feature table, group BUILD (rows 59-70, 74, 75). Pair test: host A + guest B (local TCP, pair67.start).
Usage: fbuild67.py <save> [stages]   default save "City of Joy, mission start"
stages (comma list, default all, in this order):
  build    #60 ghost, #61 cells/red preview/buildcheck, #62 helper requests, #67 quiet overlay, #68 build sound, #70 bars
  held     #69 host wall preview held during a guest building
  state    #63 building state mirrored (both directions) + #64 guest commands arrive on the host
  destroy  #62 destroy requests (guest demolishes a house)
  repair   #65 global auto repair (both directions)
  uiquiet  #66 host panel does not flicker (no borrowed selection) while the guest toggles
  alerts   #74 symbols + screen-edge alerts on the guest, a click jumps there
  market   #75 market deal by the guest runs on both sides
  obelisk  #59 obelisk built by the guest (host/guest placement compare: bot setup or mod bug)
Output: one line per check "[#<row> <name>] PASS|FAIL|INFO <details>", at the end "==== N pass / M fail".
Uses the TestApi group commands "bld*" (TestApiBuild.cs) plus the shared ones (cmd ... late, ground, tag, find, buildinfo).
Test copies only (ports 47811/47812, logs under D:/coop-test/dinao-u67/A|B)."""
import base64
import math
import re
import struct
import sys
import time
import zlib

from pair67 import call, economy, start

SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"
ALL = "build,held,state,destroy,repair,uiquiet,alerts,market,obelisk"
STAGES = [s for s in (sys.argv[2] if len(sys.argv) > 2 and sys.argv[2] not in ("", "x", "all") else ALL).split(",") if s]
LOGS = {"A": "D:/coop-test/dinao-u67/A-rel/BepInEx/dinao_coop.log", "B": "D:/coop-test/dinao-u67/B-rel/BepInEx/dinao_coop.log"}
HOUSE, BARRACKS, WALL, OBELISK, GATE = 91, 113, 171, 99, 75
# BuildingStateRecord flags (BuildingState.cs)
UPG, PAUSE, AUTO, REPAIR, STONE, WOOD, IRON, LINKON, HASLINK = 1, 2, 4, 8, 16, 32, 64, 128, 256
GATERUN, GATEOPEN, HASLIMIT, HASFLAG, HASRADIUS = 512, 1024, 2048, 4096, 8192
results = []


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

def ids(d, typ, obj=None):
    q = f"find {typ} 3000" + (f" obj {obj}" if obj is not None else "") + " not CurrentBuildingForConstruction"
    r = c(d, q)
    return set(r.get("ids", "").split()) if r.get("ok") else set()


def bstate(d, obj=-1, maxn=400):
    r = c(d, f"bldstate {obj} {maxn}")
    return r.get("b", []) if r.get("ok") else []


def bone(d, i):
    r = c(d, f"bldone {i}")
    return r.get("b") if r.get("ok") else None


def twin(entry, others):
    """The same building on the other side: same host id, else same object and the nearest place (< 1.5)."""
    for o in others:
        if o["hid"] == entry["hid"] and o["obj"] == entry["obj"]:
            return o
    best = None
    for o in others:
        if o["obj"] != entry["obj"]:
            continue
        dd = (o["x"] - entry["x"]) ** 2 + (o["z"] - entry["z"]) ** 2
        if dd < 2.25 and (best is None or dd < best[0]):
            best = (dd, o)
    return best[1] if best else None


def guest_of(host_entry):
    return twin(host_entry, bstate(b, host_entry["obj"]))


def host_of(guest_entry):
    return twin(guest_entry, bstate(a, guest_entry["obj"]))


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


def point(d, obj, x, z):
    """Select obj and point at x z like the mouse (the host also moves its preview, as the host replay does)."""
    c(d, f"ground {x:.2f} {z:.2f}")
    if d is a:
        c(d, f"cmd ConstructionMoveCommand pos {x:.2f} {z:.2f} late")
    time.sleep(0.5)
    return c(d, "buildinfo")


def select(d, obj):
    c(d, f"cmd ConstructionSelectCommand param {obj}")
    time.sleep(0.8)


def unselect_all(d):
    for i in c(d, "find Selected 100").get("ids", "").split():
        c(d, f"tag {i} - Selected")


GOOD = []


def spots(cx, cz):
    for g in list(GOOD):
        yield g
    for r in (14, 20, 26, 32, 38):
        for k in range(8):
            ang = k * math.pi / 4 + r * 0.1
            yield round(cx + r * math.cos(ang), 1), round(cz + r * math.sin(ang), 1)


def place(d, obj, cx, cz, tries=20, on_click=None):
    """d (guest b or host a) builds obj at the first spot its game allows. Returns (host new ids, spot, click info)."""
    before = ids(a, "BuildingBase", obj)
    select(d, obj)
    info = None
    for i, (x, z) in enumerate(spots(cx, cz)):
        if i >= tries:
            break
        bi = point(d, obj, x, z)
        if bi.get("obj") != obj:
            select(d, obj)
            bi = point(d, obj, x, z)
        if bi.get("allowed") != "True":
            continue
        c(d, "cmd ConstructionBuildCommand late")
        if on_click:
            info = on_click()
        new = wait_until(lambda: ids(a, "BuildingBase", obj) - before, 6, 0.5)
        if new:
            if (x, z) in GOOD:
                GOOD.remove((x, z))
            leave_build_mode(d)
            return new, (x, z), info
    leave_build_mode(d)
    return set(), None, info


def cells_dump(d):
    r = c(d, "bldcells dump")
    if not r.get("ok"):
        return None
    raw = zlib.decompress(base64.b64decode(r["z"]), -15)
    return struct.unpack(f"<{r['n']}i", raw)


# ---------------------------------------------------------------- stages

def stage_build(cx, cz):
    # host: what it shows before (negatives), then the guest builds a house
    qa0 = c(a, "bldquiet")
    c(a, "bldcells snap")
    mA, mB = mark("A"), mark("B")
    seen = {"max": 0, "objs": set(), "host": 0}

    def on_click():
        t0 = time.time()
        while time.time() - t0 < 1.6:
            g = c(b, "bldghost")
            if g.get("count", 0) > seen["max"]:
                seen["max"] = g["count"]
            for o, _age in g.get("g", []):
                seen["objs"].add(o)
            time.sleep(0.08)
        seen["host"] = c(a, "bldghost").get("count", -1)
        return seen

    new, spot, _ = place(b, HOUSE, cx, cz, on_click=on_click)
    res(60, "guest house built", bool(new), f"host new {sorted(new)} at {spot}")
    if not new:
        res(60, "ghost shows at once", False, "no guest building placed (no allowed spot)")
        return None
    hid = sorted(new)[0]
    # #60 ghost: on the guest at once after the click, gone when the building came
    res(60, "ghost shows at once", seen["max"] >= 1 and HOUSE in seen["objs"], f"guest ghosts max {seen['max']} objs {sorted(seen['objs'])}")
    shown = wait_log("B", mB, r"building shown [\d.,]+ s after the click \(91\)", 4)
    secs = None
    if shown:
        mm = re.search(r"building shown ([\d.,]+) s", shown[-1])
        secs = float(mm.group(1).replace(",", ".")) if mm else None
    res(60, "ghost replaced by the building", secs is not None and secs < 1.5, f"{shown[-1:] or 'no log'}")
    res(60, "no ghost on the host (negative)", seen["host"] == 0, f"host ghosts {seen['host']}")
    # #68 build sound on the guest, none from this path on the host
    snd = since("B", mB, r"guest build sound (SmallBuild|MediumBuild|BigBuild) \(building\)")
    res(68, "guest build sound", bool(snd), snd[-1] if snd else "no 'guest build sound' line on the guest")
    res(68, "no guest sound on the host (negative)", not since("A", mA, "guest build sound"), "")
    # #67 overlay held back on the host while the guest building is replayed
    qa1 = c(a, "bldquiet")
    held = since("A", mA, "construction overlay held back during a guest building")
    res(67, "overlay held back on the host", qa1.get("skipped", 0) > qa0.get("skipped", 0),
        f"skipped {qa0.get('skipped')} -> {qa1.get('skipped')}, ran {qa0.get('ran')} -> {qa1.get('ran')}, log {len(held)}")
    # #62 helper requests (scaffold/dust/pillar) of the new construction: host sends, guest replays
    hs = wait_log("A", mA, r"helper requests sent: \d+", 8)
    hr = wait_log("B", mB, r"helper request replayed on", 8)
    capped = len(since("A", 0, r"(helper|destroy) requests sent")) >= 40
    res(62, "helper requests host -> guest", bool(hs) and bool(hr),
        f"host '{hs[-1] if hs else '-'}' guest '{hr[-1] if hr else '-'}'" + (" (host log cap of 40 reached: INFO only)" if capped and not hs else ""))
    # #70 progress bar while building, on both
    hb = bone(a, hid)
    gb = guest_of(hb) if hb else None
    res(70, "guest twin of the new house", gb is not None, f"host {hid} guest {gb and gb['id']}")
    if hb and gb:
        res(70, "progress bar while building", hb["con"] and gb["prShow"] not in (0, 255) and hb["prShow"] not in (0, 255),
            f"host con {hb['con']} pr {hb['prFill']}/{hb['prShow']}, guest pr {gb['prFill']}/{gb['prShow']}")
    # #61 cells: the cells the new building changed on the host are the same on the guest
    time.sleep(2.0)
    diff = c(a, "bldcells diff 300")
    idx = [x[0] for x in diff.get("d", [])][:200]
    ok61, info = False, f"host changed {diff.get('changed')} cells"
    if idx:
        for _ in range(4):
            q = ",".join(map(str, idx))
            va, vb = c(a, f"bldcells at {q}").get("v", []), c(b, f"bldcells at {q}").get("v", [])
            bad = [(i, x, y) for i, x, y in zip(idx, va, vb) if x != y]
            ok61, info = not bad, f"{len(idx)} cells changed by the building, {len(bad)} differ on the guest {bad[:5]}"
            if ok61:
                break
            time.sleep(1.0)
    res(61, "guest cells equal host where the building stands", ok61 and bool(idx), info)
    # whole map (both sides at nearly the same moment, 3 tries)
    whole = None
    for _ in range(3):
        ca, cb = cells_dump(a), cells_dump(b)
        if ca is None or cb is None or len(ca) != len(cb):
            whole = f"no map ({ca is None}, {cb is None}) or sizes differ"
            break
        bad = [i for i in range(len(ca)) if ca[i] != cb[i]]
        bits = 0
        for i in bad:
            bits |= ca[i] ^ cb[i]
        whole = (len(bad), len(ca), bits)
        if not bad:
            break
        time.sleep(1.0)
    if isinstance(whole, tuple):
        res(61, "whole cell map equal", whole[0] == 0, f"{whole[0]} of {whole[1]} cells differ, differing bits {whole[2]:#x}")
    else:
        res(61, "whole cell map equal", False, whole)
    # red preview where the new house stands (guest and host agree), green at a free spot (control)
    if hb:
        x, z = hb["x"], hb["z"]
        select(b, HOUSE)
        gi = point(b, HOUSE, x, z)
        select(a, HOUSE)
        hi = point(a, HOUSE, x, z)
        leave_build_mode(a)
        res(61, "red preview on taken cells (guest = host)", gi.get("allowed") == "False" and hi.get("allowed") == "False",
            f"guest allowed {gi.get('allowed')} host allowed {hi.get('allowed')} at {x} {z}")
        free = None
        for fx, fz in spots(cx, cz):
            gf = point(b, HOUSE, fx, fz)
            if gf.get("allowed") == "True":
                free = (fx, fz)
                break
        res(61, "green preview at a free spot (control)", free is not None, f"at {free}")
        # buildcheck: a click on the taken place stays local, the host builds nothing
        point(b, HOUSE, x, z)
        m2A, m2B = mark("A"), mark("B")
        n0 = ids(a, "BuildingBase", HOUSE)
        c(b, "cmd ConstructionBuildCommand late")
        loc = wait_log("B", m2B, "guest build click stays local", 3)
        time.sleep(2.0)
        n1 = ids(a, "BuildingBase", HOUSE)
        sent = since("B", m2B, "guest -> host build")
        res(61, "buildcheck keeps a refused click local", bool(loc) and not sent and n1 == n0,
            f"guest log {loc[-1:] or '-'}, sent {len(sent)}, host houses {len(n0)} -> {len(n1)}; host '{since('A', m2A, 'guest building')[-1:]}'")
        leave_build_mode(b)
    # host's own build: overlay is NOT held back (negative of #67), no guest sound
    q0 = c(a, "bldquiet")
    hnew, hspot, _ = place(a, HOUSE, cx, cz)
    q1 = c(a, "bldquiet")
    if hnew:
        res(67, "host's own build not held back (negative)", q1.get("skipped") == q0.get("skipped"),
            f"skipped {q0.get('skipped')} -> {q1.get('skipped')} at {hspot}")
    else:
        res(67, "host's own build not held back (negative)", None, "host could not place a house")
    # #70 finished building: no progress bar on either side; the guest hides it again if its own systems show it
    left = fast_until_built()
    hb2 = bone(a, hid)
    gb2 = guest_of(hb2) if hb2 else None
    if hb2 and gb2:
        res(70, "finished building has no bar", not hb2["con"] and gb2["prShow"] in (0, 255) and hb2["prShow"] in (0, 255),
            f"in construction left {left}; host pr {hb2['prFill']}/{hb2['prShow']} guest pr {gb2['prFill']}/{gb2['prShow']} hp {gb2['hpFill']}/{gb2['hpShow']}")
        bar = gb2.get("prBar")
        if bar and gb2["prShow"] == 0:
            setr = c(b, f"set {bar} BarShowState Value 1")
            shown1 = (bone(b, gb2["id"]) or {}).get("prShow")
            back = wait_until(lambda: (bone(b, gb2["id"]) or {}).get("prShow") == 0, 4, 0.3)
            res(70, "guest bar shown by force is hidden again", shown1 not in (None, 0, 255) and bool(back),
                f"set {setr.get('ok')} shown {shown1} -> hidden again {bool(back)}")
        else:
            res(70, "guest bar shown by force is hidden again", None, f"no hidden progress bar to test (bar {bar}, show {gb2['prShow']})")
    else:
        res(70, "finished building has no bar", False, f"host {hb2 and hb2['id']} guest twin {gb2}")
    return hid


def stage_held(cx, cz):
    # host draws a wall (one point set, line not finished), the guest builds a house meanwhile
    unselect_all(a)
    select(a, WALL)
    bi = point(a, WALL, cx - 30, cz - 30)
    mA = mark("A")
    c(a, "cmd ConstructionBuildCommand late")
    pts = wait_until(lambda: c(a, "bldquiet").get("wallPts", 0) >= 1, 3)
    q0 = c(a, "bldquiet")
    prev0 = c(a, "find CurrentBuildingForConstruction 200").get("count")
    res(69, "host wall line started", bool(pts), f"wall points {q0.get('wallPts')} obj {q0.get('wallObj')}; buildinfo obj {bi.get('obj')} log {since('A', mA, 'host wall point')[-1:]}")
    if not pts:
        leave_build_mode(a)
        return
    mA = mark("A")
    new, spot, _ = place(b, HOUSE, cx, cz)
    time.sleep(1.5)
    drawn = since("A", mA, r"own preview drawn meanwhile: (\d+) parts")
    n = int(re.search(r"(\d+) parts", drawn[-1]).group(1)) if drawn else 0
    res(69, "guest building while the host draws", bool(new), f"host new {sorted(new)} at {spot}; '{since('A', mA, 'host is drawing a wall')[-1:]}'")
    res(69, "host preview drawn meanwhile", n > 0, f"{drawn[-1:] or 'no log'}")
    again = since("A", mA, r"host's own wall line set up again")
    q1 = c(a, "bldquiet")
    prev1 = c(a, "find CurrentBuildingForConstruction 200").get("count")
    obj1 = c(a, "buildinfo").get("obj")
    res(69, "host wall line kept", bool(again) and obj1 == WALL and q1.get("wallPts") == q0.get("wallPts") and prev1 == prev0,
        f"{again[-1:] or 'no set-up-again log'}; obj {obj1}; points {q0.get('wallPts')} -> {q1.get('wallPts')}; previews {prev0} -> {prev1}")
    leave_build_mode(a)
    # negative: without a host wall the held view is not used
    mA = mark("A")
    new2, _, _ = place(b, HOUSE, cx, cz)
    res(69, "no held view without a host wall (negative)", bool(new2) and not since("A", mA, "own preview drawn meanwhile|host is drawing a wall"),
        f"guest house {sorted(new2)}")


def act_on(d, entry, cmd, wait=2.5):
    """Side d selects its building like a click, gives one building command like a button, deselects."""
    unselect_all(d)
    c(d, f"tag {entry['id']} + Selected")
    time.sleep(0.6)
    c(d, f"cmd {cmd} late")
    time.sleep(wait)
    c(d, f"tag {entry['id']} - Selected")
    time.sleep(0.4)


def view(e):
    return (e["f"] & ~(GATERUN | GATEOPEN), e["limit"], e["radius"], e["rmax"], round(e["fx"], 1), round(e["fz"], 1))


def mirrored(h, g):
    return h is not None and g is not None and view(h) == view(g)


def try_cmd(label, hpair, cmd, field, actor):
    """One building command by actor (b = guest, #64 + #63; a = host, #63 mirror). Measures the host change and the guest copy."""
    hent, gent = hpair
    me = gent if actor is b else hent
    h0 = bone(a, hent["id"])
    mA = mark("A")
    act_on(actor, me, cmd)
    h1 = bone(a, hent["id"])
    g1 = wait_until(lambda: (lambda g: g if mirrored(h1, g) else None)(bone(b, gent["id"])), 3) or bone(b, gent["id"])
    changed = h0 is not None and h1 is not None and field(h0) != field(h1)
    name = cmd.split()[0]
    who = "guest" if actor is b else "host"
    if actor is b:
        applied = since("A", mA, f"applied guest command .*{name}")
        res(64, f"{label}: guest {name} arrives", bool(applied),
            f"host log {len(applied)}, host {field(h0) if h0 and field else '-'} -> {field(h1) if h1 and field else '-'}")
    if changed:
        res(63, f"{label}: {who} {name} mirrored", mirrored(h1, g1), f"host {view(h1)} guest {view(g1) if g1 else None}")
    else:
        res(63, f"{label}: {who} {name} mirrored", None, f"the game did not change the host building ({field(h0) if h0 and field else '-'}): not a proof")
    return changed


def stage_state(cx, cz):
    hs = bstate(a)
    gs = bstate(b)

    def pick(pred, obj=None):
        for h in hs:
            if (obj is None or h["obj"] == obj) and not h["con"] and pred(h):
                g = twin(h, gs)
                if g:
                    return h, g
        return None

    house = pick(lambda h: True, HOUSE)
    worker = pick(lambda h: h["f"] & HASLIMIT and h["f"] & HASRADIUS) or pick(lambda h: h["f"] & HASLIMIT)
    trainer = pick(lambda h: h["f"] & HASFLAG)
    gate = pick(lambda h: True, GATE)
    print(f"targets: house {house and house[0]['id']} worker {worker and (worker[0]['id'], worker[0]['obj'])} "
          f"trainer {trainer and (trainer[0]['id'], trainer[0]['obj'])} gate {gate and gate[0]['id']}", flush=True)
    # start state equal for every paired building (mirror of record -5)
    pairs = [(h, twin(h, gs)) for h in hs]
    pairs = [p for p in pairs if p[1]]
    bad = [(h["id"], h["obj"], view(h), view(g)) for h, g in pairs if view(h) != view(g)]
    res(63, "all buildings: state equal at start", bool(pairs) and not bad, f"{len(pairs)} paired, {len(bad)} differ {bad[:3]}")
    f_auto = lambda e: e["f"] & AUTO
    if house:
        try_cmd("house", house, "BuildingAutoRepairCommand", f_auto, b)
        try_cmd("house", house, "BuildingAutoRepairCommand", f_auto, a)   # back, by the host: guest follows
        # upgrade + cancel upgrade (the game may refuse an upgrade: research or resources)
        if try_cmd("house", house, "BuildingUpgradeCommand", lambda e: e["f"] & UPG, b):
            try_cmd("house", house, "BuildingCancelUpgradeCommand", lambda e: e["f"] & UPG, b)
        # repair: the host damages the house (test setup), the guest orders the repair
        hh = house[0]["id"]
        dmg = c(a, f"set {hh} Health currentHealth 5")
        time.sleep(1.5)
        if not try_cmd("house", house, "BuildingRepairCommand", lambda e: e["f"] & REPAIR, b):
            print(f"  repair setup: set health {dmg}", flush=True)
    else:
        res(63, "house: state commands", False, "no paired finished house")
    if worker:
        for p in (1, 0):
            try_cmd(f"workers obj {worker[0]['obj']}", worker, f"WorkersDistributionLimitChangeCommand param {p}", lambda e: e["limit"], b)
        try_cmd(f"workers obj {worker[0]['obj']}", worker, "WorkersDistributionLimitChangeCommand param 1", lambda e: e["limit"], a)
        if worker[0]["f"] & HASRADIUS:
            for p in (1, 0):
                try_cmd(f"radius obj {worker[0]['obj']}", worker, f"WorkersRadiusChangeCommand param {p}", lambda e: e["radius"], b)
            try_cmd(f"radius obj {worker[0]['obj']}", worker, "WorkersRadiusChangeCommand param 1", lambda e: e["radius"], a)
    else:
        res(63, "workers/radius", None, "no paired building with a worker limit in this save")
    if trainer:
        h = trainer[0]
        try_cmd(f"rally obj {h['obj']}", trainer, f"UnitTrainerFlagSetCommand pos {h['x'] + 12:.1f} {h['z'] + 7:.1f}", lambda e: (e["fx"], e["fz"]), b)
        try_cmd(f"rally obj {h['obj']}", trainer, f"UnitTrainerFlagSetCommand pos {h['x'] - 9:.1f} {h['z'] + 11:.1f}", lambda e: (e["fx"], e["fz"]), a)
    else:
        res(63, "rally point", None, "no paired trainer building in this save")
    # construction site: pause + resource locks (the guest builds a house and acts on it while it is built)
    new, spot, _ = place(b, HOUSE, cx, cz)
    site = None
    if new:
        hsite = bone(a, sorted(new)[0])
        gsite = guest_of(hsite) if hsite else None
        site = (hsite, gsite) if hsite and gsite else None
    if site:
        try_cmd("site", site, "BuildingConstructionPauseCommand param 0", lambda e: e["f"] & PAUSE, b)
        try_cmd("site", site, "BuildingConstructionPauseCommand param 0", lambda e: e["f"] & PAUSE, a)
        for p in (0, 1, 2):
            try_cmd("site", site, f"ResourceRestrictionCommand param {p}", lambda e: e["f"] & (STONE | WOOD | IRON), b)
    else:
        res(63, "site: pause + resource locks", False, f"no guest construction site (new {sorted(new)})")
    if gate:
        # a gate opens/closes over a moment: OpenCloseGateProcess shows up on the host and the guest
        hg, gg = gate
        mA = mark("A")
        act_on(b, gg, "GateToggleCommand", wait=0.2)
        run = wait_until(lambda: (bone(a, hg["id"]) or {}).get("f", 0) & GATERUN, 4, 0.15)
        grun = wait_until(lambda: (bone(b, gg["id"]) or {}).get("f", 0) & GATERUN, 4, 0.15)
        res(64, "gate: guest GateToggleCommand arrives", bool(since("A", mA, "applied guest command .*GateToggleCommand")) and bool(run), f"host gate moving {bool(run)}")
        res(63, "gate: moving on the guest too", bool(run) and bool(grun), f"guest gate moving {bool(grun)}")
    else:
        res(63, "gate", None, "no gate in this save (needs a wall with a gate)")
    res(63, "work link", None, "not covered: WorkLinkSetCommand needs a picked target; record field HasLink/LinkOn is compared in 'state equal' only")


def stage_destroy(cx, cz):
    new, spot, _ = place(b, HOUSE, cx, cz)
    if not new:
        res(62, "destroy requests host -> guest", False, "no house to demolish")
        return
    fast_until_built()
    h = bone(a, sorted(new)[0])
    g = guest_of(h) if h else None
    if not g:
        res(62, "destroy requests host -> guest", False, f"no guest twin of {sorted(new)}")
        return
    mA, mB = mark("A"), mark("B")
    act_on(b, g, "BuildingDestroyCommand", wait=1.0)
    ds = wait_log("A", mA, r"destroy requests sent: \d+", 6)
    dr = wait_log("B", mB, r"destroy request replayed on", 6)
    res(64, "guest BuildingDestroyCommand arrives", bool(since("A", mA, "applied guest command .*BuildingDestroyCommand")), "")
    res(62, "destroy requests host -> guest", bool(ds) and bool(dr), f"host '{ds[-1] if ds else '-'}' guest '{dr[-1] if dr else '-'}'")
    gone = wait_until(lambda: bone(a, h["id"]) is None and bone(b, g["id"]) is None, 25, 1.0)
    res(62, "house gone on both", bool(gone), f"host {bone(a, h['id']) is None} guest {bone(b, g['id']) is None}")


def repair_view(d):
    r = c(d, "bldrepair")
    return {k: v for k, v in r.items() if k != "ok"}


def stage_repair():
    unselect_all(a)
    unselect_all(b)
    for actor, who in ((b, "guest"), (a, "host")):
        h0, g0 = repair_view(a), repair_view(b)
        mA = mark("A")
        c(actor, "cmd AutoRepairGlobalCommand late")
        time.sleep(2.5)
        h1 = repair_view(a)
        g1 = wait_until(lambda: (lambda g: g if g == h1 else None)(repair_view(b)), 4) or repair_view(b)
        if actor is b:
            res(64, "guest AutoRepairGlobalCommand arrives", bool(since("A", mA, "applied guest command .*AutoRepairGlobalCommand")), "")
        res(65, f"global auto repair by the {who}", h1 != h0 and g1 == h1, f"host {h0} -> {h1}; guest {g0} -> {g1}")


def stage_uiquiet(cx, cz):
    hs, gs = bstate(a, HOUSE), bstate(b, HOUSE)
    pair = next(((h, twin(h, gs)) for h in hs if not h["con"] and twin(h, gs)), None)
    if not pair:
        res(66, "host panel quiet", False, "no paired house")
        return
    unselect_all(a)
    q0 = c(a, "bldquiet")
    gsel = pair[1]["id"]
    unselect_all(b)
    c(b, f"tag {gsel} + Selected")
    time.sleep(0.6)
    sels = []
    for k in range(6):
        c(b, "cmd " + ("AutoRepairGlobalCommand" if k % 3 == 2 else "BuildingAutoRepairCommand") + " late")
        for _ in range(6):
            time.sleep(0.25)
            sels.append(c(a, "find Selected 50").get("count", 0))
    time.sleep(2.0)
    c(b, f"tag {gsel} - Selected")
    q1 = c(a, "bldquiet")
    res(66, "guest commands applied on the host", q1.get("applied", 0) - q0.get("applied", 0) >= 6, f"applied {q0.get('applied')} -> {q1.get('applied')}")
    res(66, "host UI shows no borrowed selection", q1.get("leaks") == q0.get("leaks"), f"leaks {q0.get('leaks')} -> {q1.get('leaks')}, quiet frames now {q1.get('quiet')}")
    res(66, "host selection given back", q1.get("gameSel") == 0 and c(a, "find Selected 50").get("count", 0) == 0,
        f"game selection {q1.get('gameSel')}; Selected seen during the replay (borrowed, max) {max(sels) if sels else '-'}")
    # leave both auto repairs as they were: odd number of global toggles above (2): even; house toggles 4: even


def ind_set(d):
    r = c(d, "bldind")
    return {(s[0], s[1]) for s in r.get("s", [])}, r.get("count", 0)


def alert_types(d):
    out = {}
    for s in c(d, "bldalerts").get("alerts", []):
        mm = re.match(r"(\w+)=(-?\d+):(\d+)(\(hidden\))?", s)
        if mm and not mm.group(4):
            out[mm.group(1)] = (int(mm.group(2)), int(mm.group(3)))
    return out


def stage_simbuild(cx, cz):
    """0.4.1 (Review ANALYSE-singleton): host and guest click 'build' in the same moment; DropForeign must not drop the
    host's ConstructionBuildCommand. Both houses must stand on the host and on the guest."""
    import threading
    before_a, before_b = ids(a, "BuildingBase", HOUSE), ids(b, "BuildingBase", HOUSE)
    sp = [p for p in spots(cx, cz)]
    ready = {}
    # spots far apart (40 m), so one house cannot block the other's spot
    for d, name, lst in ((a, "host", sp), (b, "guest", [p for p in spots(cx + 40, cz)][:40])):
        select(d, HOUSE)
        for (x, z) in lst[:40]:
            bi = point(d, HOUSE, x, z)
            if bi.get("obj") != HOUSE:
                select(d, HOUSE)
                bi = point(d, HOUSE, x, z)
            if bi.get("allowed") == "True" and not (name == "guest" and "host" in ready and math.hypot(x - ready["host"][0], z - ready["host"][1]) < 25):
                ready[name] = (x, z)
                break
    if len(ready) < 2:
        res(0, "simultaneous build: both found a spot", False, str(ready))
        leave_build_mode(a); leave_build_mode(b)
        return
    # the host spot must not overlap the guest preview: check both are still allowed right before the click
    for d, name in ((a, "host"), (b, "guest")):
        info = c(d, "buildinfo")
        print("preclick", name, ready[name], {k: info.get(k) for k in ("obj","preview","allowed","resources","override")}, flush=True)
        if info.get("obj") != HOUSE or info.get("allowed") != "True" or info.get("resources") != "True":
            res(0, "simultaneous build: preview still buildable", False, name + " " + str(info))
            leave_build_mode(a); leave_build_mode(b)
            return
    gate = threading.Barrier(2)

    def click(d):
        gate.wait()
        c(d, "cmd ConstructionBuildCommand late")
    th = [threading.Thread(target=click, args=(d,)) for d in (a, b)]
    for t in th:
        t.start()
    for t in th:
        t.join()
    ok = wait_until(lambda: len(ids(a, "BuildingBase", HOUSE) - before_a) >= 2 and len(ids(b, "BuildingBase", HOUSE) - before_b) >= 2, 12, 0.5)
    na, nb = len(ids(a, "BuildingBase", HOUSE) - before_a), len(ids(b, "BuildingBase", HOUSE) - before_b)
    newp = sorted(ids(a, "BuildingBase", HOUSE) - before_a)
    res(0, "host and guest build in the same moment: both houses stand on both", bool(ok), f"spots {ready}; new houses host {na} guest {nb}; host new ids {newp}")
    leave_build_mode(a); leave_build_mode(b)


def stage_ind(cx=0.0, cz=0.0):
    """0.4.1 #74 (helper analysis 2026-12-15): pausing a self-producer makes SelfProducerPauseJob add indicator type 32
    (Paused) over it. The host pauses one like its button; both sides must show the same symbols, then none after resume."""
    sp = c(a, "find SelfProducer 40 not CurrentBuildingForConstruction").get("ids", "").split()
    if not sp:
        objs = c(a, "bldobj SelfProducer").get("objs", [])
        if not objs:  # Review #74: ids above 600 and LinkedEntityGroup children (TestApi spprefab, 0.4.1)
            r = c(a, "bldsp SelfProducer 20000")
            print("bldsp:", str(r)[:400], flush=True)
            objs = [int(str(x).split(":")[0]) for x in r.get("objs", [])] or c(a, "bldobj SelfProducer 601 4095").get("objs", [])  # Review #74: ids above 600
        print("no self-producer in the save; prefab ids:", objs, flush=True)
        for o in objs[:4]:
            new, spot, _ = place(a, o, cx, cz, tries=30)
            if new:
                print(f"host built self-producer {o} {sorted(new)} at {spot}", flush=True)
                fast_until_built(200)
                break
        sp = c(a, "find SelfProducer 40 not CurrentBuildingForConstruction").get("ids", "").split()
    if not sp:
        res(74, "self-producer for the pause symbol", False, "[BLOCKED] kein SelfProducer im Spielstand (no SelfProducer on the host); #74 counts from zr82 only")
        return
    e = sp[0]
    print(f"    self-producers {len(sp)}, using {e}; before {str(c(a, f'bldindof {e}'))[:500]}", flush=True)
    ha0, na0 = ind_set(a)
    p0 = c(a, f"bldindof {e}").get("paused")
    par = 1
    act_on(a, {"id": e}, "SelfProducerPauseCommand param 1")
    if c(a, f"bldindof {e}").get("paused") == p0:
        par = 0  # unknown which parameter pauses: the other one
        act_on(a, {"id": e}, "SelfProducerPauseCommand param 0")
    time.sleep(3)
    print(f"    pause param {par}, paused {p0} -> {c(a, f'bldindof {e}').get('paused')}", flush=True)
    print(f"    after pause host {str(c(a, f'bldindof {e}'))[:700]}", flush=True)
    ge = (c(b, f"uwire in {e}").get("ids") or ["null"])[0]
    if ge != "null":
        print(f"    after pause guest {ge} {str(c(b, f'bldindof {ge}'))[:700]}", flush=True)
    ok = None
    for _ in range(5):
        ha, na = ind_set(a)
        gb, nb = ind_set(b)
        ok = ha == gb
        if ok and na > na0:
            break
        time.sleep(2)
    print(f"    bldind host {na0} -> {na}: {sorted(ha)[:6]}; guest {nb}: {sorted(gb)[:6]}", flush=True)
    res(74, "pause symbol over the self-producer on the host", na > na0, f"host {na0} -> {na}")
    res(74, "symbols over buildings equal (pause symbol)", bool(ok) and na > na0, f"host {na} guest {nb}; only host {sorted(ha - gb)[:4]} only guest {sorted(gb - ha)[:4]}")
    act_on(a, {"id": e}, f"SelfProducerPauseCommand param {1 - par}")
    if c(a, f"bldindof {e}").get("paused") != p0:
        act_on(a, {"id": e}, f"SelfProducerPauseCommand param {par}")
    time.sleep(3)
    gone = wait_until(lambda: (lambda h, g: True if h[1] <= na0 and h[0] == g[0] else None)(ind_set(a), ind_set(b)), 10, 1)
    res(74, "symbol gone on both after resume", bool(gone), f"host {ind_set(a)[1]} guest {ind_set(b)[1]}; {str(c(a, f'bldindof {e}'))[:300]}")


def stage_alerts(cx, cz):
    # test setup on the host: a few citizens die (corpses alert) and a house is damaged
    cits = c(a, "find Citizen 8").get("ids", "").split()
    for e in cits[:5]:
        c(a, f"set {e} Health currentHealth 0")
    # plus damaged houses (repair symbols); also the fallback if the type name Citizen is not found
    dmg = [h["id"] for h in bstate(a, HOUSE) if not h["con"]][:3]
    if not dmg:
        # 0.4.1 build4: the City of Joy start has no finished house (obj 91); damage other finished buildings instead
        # (not the town hall: losing it ends the mission)
        allb = [h for h in bstate(a) if not h["con"]]
        print(f"    no house; building objs {sorted({h.get('obj') for h in allb})[:20]}", flush=True)
        dmg = [h["id"] for h in allb if h.get("obj") not in (None,) and "TownHall" not in c(a, f"comps {h['id']}").get("comps", "")][:3]
    for e in dmg:
        c(a, f"set {e} Health currentHealth 5")
    print(f"alerts setup: {len(cits[:5])} citizens killed, houses damaged {dmg}", flush=True)
    # 0.4.1 build6: damage + corpses give no building symbol in 6.7 (0 Indicator entities). A paused construction
    # site shows the pause symbol (ProcessBuildingPausedIndicator); the host builds one and pauses it like a button.
    new, spot, _ = place(a, HOUSE, cx, cz, tries=30)
    if new:
        hs = bone(a, sorted(new)[0])
        if hs:
            act_on(a, hs, "BuildingConstructionPauseCommand param 0")
            print(f"    paused host site {hs['id']} at {spot} f={(bone(a, hs['id']) or {}).get('f')}", flush=True)
    else:
        print("    no host construction site for the pause symbol", flush=True)
    time.sleep(6)
    ok = None
    for _ in range(4):
        ha, na = ind_set(a)
        gb, nb = ind_set(b)
        ok = ha == gb
        if ok:
            break
        time.sleep(2)
    res(74, "symbols over buildings equal", ok and na > 0, f"host {na} guest {nb}; only host {sorted(ha - gb)[:4]} only guest {sorted(gb - ha)[:4]}")
    if na == 0:
        for d0 in (a, b):
            r0 = c(d0, "bldind")
            print(f"    bldind {'A' if d0 == a else 'B'}: indicators {r0.get('indicators')} viewTypes {r0.get('viewTypes')} target {r0.get('ind0target')} comps {r0.get('ind0')} parts {r0.get('ind0parts')} {r0.get('diagErr', '')}", flush=True)
    al = wait_until(lambda: (lambda h, g: (h, g) if h and set(h) == set(g) else None)(alert_types(a), alert_types(b)), 8, 1.0)
    ha, gb = (al if al else (alert_types(a), alert_types(b)))
    res(74, "screen-edge alerts equal", bool(al), f"host {ha} guest {gb}")
    if not gb:
        res(74, "alert click jumps there", None, "no visible alert on the guest")
        return
    name, (tnum, _) = next(iter(gb.items()))
    c(b, "ground off")
    before, hbefore = c(b, "buildinfo").get("camground"), c(a, "buildinfo").get("camground")
    c(b, f"cmd ClickUIIndicatorLeftCommand param {tnum} late")
    moved = wait_until(lambda: c(b, "buildinfo").get("camground") != before, 3, 0.3)
    after, hafter = c(b, "buildinfo").get("camground"), c(a, "buildinfo").get("camground")
    res(74, f"alert click jumps there ({name})", bool(moved), f"guest camera {before} -> {after}")
    res(74, "host camera stays (negative)", hafter == hbefore, f"host camera {hbefore} -> {hafter}")


def stage_market(cx, cz):
    mk = c(a, "bldmarket")
    print("market host:", mk, "guest:", c(b, "bldmarket"), flush=True)
    if mk.get("Market", 0) <= 0:
        objs = c(a, "bldobj Market").get("objs", [])
        print("market object ids:", objs, flush=True)
        if objs:
            new, spot, _ = place(b, objs[0], cx, cz, tries=30)
            print(f"guest market {sorted(new)} at {spot}", flush=True)
            fast_until_built(200)
            mk = c(a, "bldmarket")
    if mk.get("Market", 0) <= 0:
        res(75, "market deal on both", False, f"no market (bldmarket {mk})")
        return
    unselect_all(b)
    ea0, eb0 = economy(a)[0], economy(b)[0]
    hdeal0 = c(a, "blddeal").get("deal")
    gd = c(b, "blddeal 2 20 1 5")
    m = {s: mark(s) for s in "AB"}
    c(b, "cmd MarketDealCommand late")
    fly = wait_until(lambda: (lambda x, y: (x, y) if x.get("AirshipFlight", 0) > 0 and y.get("AirshipFlight", 0) > 0 else None)(c(a, "bldmarket"), c(b, "bldmarket")), 10, 0.5)
    res(75, "guest MarketDealCommand arrives", bool(since("A", m["A"], "applied guest command .*MarketDealCommand")), f"guest deal {gd.get('deal')}")
    res(75, "zeppelin flies on both", bool(fly), f"{fly}")
    print("guest replay log:", since("B", m["B"], "ran host command locally too|MarketDeal")[-2:], flush=True)
    c(a, "timecmd 5")
    wait_until(lambda: c(a, "bldmarket").get("AirshipFlight", 0) == 0 and c(a, "bldmarket").get("AirshipUnloading", 0) == 0, 150, 3)
    c(a, "timecmd 3")
    time.sleep(4)
    ea1, eb1 = economy(a)[0], economy(b)[0]
    moved = {k: (ea0.get(k), ea1.get(k)) for k in ea1 if ea0.get(k) != ea1.get(k)}
    diff = {k: (ea1.get(k), eb1.get(k)) for k in set(ea1) | set(eb1) if ea1.get(k) != eb1.get(k)}
    res(75, "deal changed the host's goods", bool(moved), f"{moved}")
    res(75, "goods equal on both after the deal", not diff, f"{diff}" if diff else " ".join(f"{k}={v}" for k, v in ea1.items()))
    hdeal1 = c(a, "blddeal").get("deal")
    print(f"host market panel deal {hdeal0} -> {hdeal1} (the host replays with the guest's values)", flush=True)


def stage_obelisk(cx, cz):
    for who, d in (("host", a), ("guest", b)):
        print(f"{who} avail:", c(d, "bldavail"), flush=True)
    p99, p91 = c(a, f"bldprefab {OBELISK}"), c(a, f"bldprefab {HOUSE}")
    only = sorted(set(p99.get("comps", "").split()) - set(p91.get("comps", "").split()))
    print("obelisk prefab, components a house has not:", only, flush=True)
    print("cell flags (host):", c(a, "bldcells flags").get("flags"), flush=True)
    grid = [(round(cx + gx, 1), round(cz + gz, 1)) for gx in range(-60, 61, 10) for gz in range(-60, 61, 10)]
    allowed, cells = {}, {}
    for who, d in (("host", a), ("guest", b)):
        select(d, OBELISK)
        ok = []
        for x, z in grid:
            bi = point(d, OBELISK, x, z)
            if bi.get("obj") != OBELISK:
                select(d, OBELISK)
                bi = point(d, OBELISK, x, z)
            if bi.get("allowed") == "True":
                ok.append((x, z))
            cells.setdefault(who, {})[(x, z)] = (bi.get("allowed"), bi.get("resources"), bi.get("cell"))
        leave_build_mode(d)
        allowed[who] = ok
        print(f"obelisk scan {who}: {len(ok)} of {len(grid)} allowed {ok[:10]}; last {bi}", flush=True)
    ha, gb = set(allowed["host"]), set(allowed["guest"])
    res(59, "host finds an obelisk spot", bool(ha), f"{len(ha)} of {len(grid)}")
    if not ha and not gb:
        res(59, "cause", None, "host AND guest refuse the obelisk at every spot where houses may stand: a game rule "
            "(placement/unlock), not a mirror bug -> accept7 FAIL was a bot/test setup issue")
        res(59, "obelisk built by the guest", False, "no spot the game allows (bot setup)")
        return
    mism = sorted(ha ^ gb)
    res(59, "guest and host judge obelisk spots the same", not mism,
        f"{len(mism)} differ: {[(s, cells['host'][s], cells['guest'][s]) for s in mism[:4]]}")
    targets = sorted(ha & gb) or sorted(ha)
    GOOD[:0] = targets[:6]
    before = ids(a, "BuildingBase", OBELISK), ids(b, "BuildingBase", OBELISK)
    new, spot, _ = place(b, OBELISK, cx, cz, tries=8)
    time.sleep(3)
    gnew = ids(b, "BuildingBase", OBELISK) - before[1]
    res(59, "obelisk built by the guest", bool(new) and bool(gnew), f"host new {sorted(new)} guest new {sorted(gnew)} at {spot}")


# ---------------------------------------------------------------- main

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
    cx, cz = (float(v.replace(",", ".")) for v in cg.split()) if cg else (0.0, 0.0)
    print(f"centre (guest camera) {cx:.1f} {cz:.1f}; stages {STAGES}", flush=True)
    # house spots both games allow (shared by the stages)
    for who, d in (("guest", b), ("host", a)):
        select(d, HOUSE)
        good = []
        for gx in range(-30, 31, 10):
            for gz in range(-30, 31, 10):
                bi = point(d, HOUSE, cx + gx, cz + gz)
                if bi.get("allowed") == "True":
                    good.append((round(cx + gx, 1), round(cz + gz, 1)))
        GOOD[:] = good if who == "guest" else [g for g in GOOD if g in good]
        leave_build_mode(d)
    print(f"house spots both allow: {len(GOOD)} {GOOD[:8]}", flush=True)
    for s in STAGES:
        t0 = time.time()
        print(f"---- stage {s}", flush=True)
        if s == "build":
            stage_build(cx, cz)
        elif s == "held":
            stage_held(cx, cz)
        elif s == "state":
            stage_state(cx, cz)
        elif s == "destroy":
            stage_destroy(cx, cz)
        elif s == "repair":
            stage_repair()
        elif s == "uiquiet":
            stage_uiquiet(cx, cz)
        elif s == "alerts":
            stage_alerts(cx, cz)
        elif s == "ind":
            stage_ind(cx, cz)
        elif s == "simbuild":
            stage_simbuild(cx, cz)
        elif s == "market":
            stage_market(cx, cz)
        elif s == "obelisk":
            stage_obelisk(cx, cz)
        else:
            res(0, f"stage {s}", False, "unknown stage")
        print(f"---- stage {s} took {time.time() - t0:.0f} s", flush=True)
    errs = since("A", 0, r"ERROR|Exception") + since("B", 0, r"ERROR|Exception")
    res(0, "no mod errors in the logs", not errs, f"{len(errs)} {errs[:3]}")
except Dead as ex:
    res(0, "copies alive", False, str(ex))
finally:
    for d in (a, b):
        call(d, "timecmd 3")
npass = sum(1 for r in results if r[2] is True)
nfail = sum(1 for r in results if r[2] is False)
print(f"==== {npass} pass / {nfail} fail")
sys.exit(0 if nfail == 0 else 1)
