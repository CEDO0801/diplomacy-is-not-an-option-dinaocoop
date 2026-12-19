"""Parity A01..A26. Run like fui67.py: SAVE [all|118,122,...].
Only isolated test copies. Changes resources, builds and casts. #123 disbands one
soldier, #129 drops TCP, #130/132 write unique test saves, #137 ends an endless
run, #133/142 return to menu. Requires TestApiParity and TestApiParity2.
"""
import math
import sys
import time
from pair67 import call, start
from fsesslib67 import Mark, res, finish, until, ss, ingame, clock

SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"
NAMES = dict(enumerate((
    "Q/E and farm orientation", "wall undo and close", "host farm resume",
    "construction queue priority", "self production pause/resume", "guest disband",
    "formation commands", "repeat cast", "concurrent rays", "right drag gates",
    "research mark set and tie", "silent research timeout", "guest save routing",
    "guest auto-continue", "join save timing", "menu input isolation",
    "friend lists", "code editing", "Steam failure detail", "mission end statistics",
    "free sandbox spells", "life and projectile states", "replacement hit test",
    "unemployed identities and workers", "early cutscene skip", "Steam presence"
), 118))


class Blocked(Exception):
    pass


def check(ok, detail):
    if not ok:
        raise AssertionError(str(detail))


def c(d, cmd):
    r = call(d, cmd)
    check(r and not r.get("dead") and r.get("ok", True) and not r.get("error"),
          (cmd, r))
    return r


def wait(fn, why, secs=8):
    result = until(fn, secs, 0.25)
    check(result, why)
    return result


def ids(d, kind):
    r = c(d, f"find {kind} 4096")
    values = r["ids"].split()
    check(len(values) == r["count"], ("truncated", kind, r["count"]))
    return set(values)


def wire(d, values, direction="out"):
    values = list(values)
    result = []
    for i in range(0, len(values), 32):
        result.extend(c(d, "uwire " + direction + " " + " ".join(values[i:i+32]))["ids"])
    check(len(result) == len(values) and "null" not in result and len(set(result)) == len(result),
          ("unmapped or duplicate", values[:6], result[:6]))
    return set(result)


def select(d, e=None):
    for old in c(d, "usel")["ids"]:
        c(d, f"tag {old} - Selected")
    if e:
        c(d, f"tag {e} + Selected")
    c(d, "selupd")
    wait(lambda: set(c(d, "usel")["ids"]) == ({e} if e else set()), "selection mismatch")


def producer(a, b):
    hosts = ids(a, "SelfProducer")
    def paused(d, e):
        value = str(c(d, f"bldindof {e}")["paused"]).lower()
        check(value in ("true","false","0","1"), ("paused",value))
        return value in ("true","1")
    for g in sorted(ids(b, "SelfProducer")):
        h = next(iter(wire(b, [g])))
        if h in hosts and paused(a, h) == paused(b, g) == False:
            break
    else:
        raise Blocked("save needs a running mirrored SelfProducer")
    select(b, g)
    try:
        for state in (True, False):
            c(b, f"cmd SelfProducerPauseCommand param {int(state)} late")
            wait(lambda: paused(a, h) == paused(b, g) == state, (h, g, "paused", state))
    finally:
        select(b)
    return f"{g} -> {h}: 0/1/0"


def army(d):
    r = c(d, "uarmy 1000")
    check(len(r["units"]) == r["count"], "army truncated")
    return {u["id"] for u in r["units"]}


def disband(a, b):
    before = army(a)
    guests = sorted(army(b))
    if len(guests) < 2:
        raise Blocked("save needs two soldiers")
    g = guests[0]
    h = next(iter(wire(b, [g])))
    check(h in before, ("missing soldier", h))
    select(b, g)
    try:
        check(c(b, "usel")["wire"] == [h], "wrong selected wire ID")
        c(b, "cmd UnitDisbandCommand param 0 late")
        wait(lambda: h not in army(a) and g not in army(b), "selected soldier still present", 15)
        check(before - army(a) == {h} and set(guests) - army(b) == {g}, "wrong losses")
    finally:
        select(b)
    return f"only {g} -> {h} removed"


def drag(d, alt):
    u = c(d, "uiping")
    x, y = u["sw"] / 2, u["sh"] / 2
    v = c(d, f"vin mouse {x:.0f} {y:.0f}")
    time.sleep(.15)
    try:
        if alt:
            c(d, "vin key down LeftAlt")
            time.sleep(.12)
        c(d, "vin down 1")
        time.sleep(.12)
        for i in range(1, 11):
            c(d, f"vin mouse {x+16*i:.0f} {y:.0f}")
            time.sleep(.05)
        time.sleep(.3)
    finally:
        call(d, "vin up 1")
        call(d, "vin key up LeftAlt")
    time.sleep(.7)
    w = c(d, f"vin mouse {x:.0f} {y:.0f}")
    return math.hypot(w["cx"]-v["cx"], w["cz"]-v["cz"]), w["drag"]-v["drag"]


def drag_gates(a, b):
    out = []
    for d in (a, b):
        trainers = ids(d, "UnitTrainer")
        buildings = {x["id"] for x in c(d, "bldstate")["b"] if not x["con"]}
        if not (buildings - trainers) or not (trainers & buildings):
            raise Blocked("save needs completed trainer and non-trainer")
        c(d, "vin on")
        try:
            for label, e in (("normal", min(buildings-trainers)), ("trainer", min(buildings & trainers)), ("preview", None)):
                for alt in (False, True):
                    select(d, e)
                    if e is None:
                        c(d, "cmd ConstructionSelectCommand param 91")
                        wait(lambda: str(c(d, "buildinfo")["obj"]) == "91", "preview missing")
                    try:
                        dist, frames = drag(d, alt)
                        out.append((label, alt, round(dist, 1), frames))
                        move = alt or label == "normal"
                        check((dist > 3 and frames > 0) if move else (dist < 1 and frames == 0), out)
                    finally:
                        if e is None:
                            for _ in range(2):
                                call(d, "cmd ConstructionCancelCommand late")
                                time.sleep(.4)
        finally:
            call(d, "vin off")
            select(d)
    return out


def marks(a, b):
    def marked(d):
        return set(filter(None, c(d, "uiresearch")["marked"].split(",")))
    def toggle(d, i):
        c(d, "vin key down LeftAlt")
        try:
            time.sleep(.15)
            c(d, f"uiresearch click {i}")
            time.sleep(.2)
        finally:
            call(d, "vin key up LeftAlt")
    try:
        for d in (a, b):
            c(d, "vin on")
            if not c(d, "rpanel")["rwin"]:
                c(d, "rpanel toggle")
        wait(lambda: all(c(d, "rpanel")["rwin"] for d in (a,b)), "research windows")
        time.sleep(1)
        initial = marked(a)
        check(initial == marked(b), "different initial marks")
        shared = set(map(str, c(a, "uiresearch list")["ids"])) & set(map(str, c(b, "uiresearch list")["ids"]))
        states = [c(d, "research") for d in (a,b)]
        for r in states:
            shared -= set(str(r["done"]).split(",")) | {str(r["cur"])}
        available = sorted(shared - initial)
        if len(available) < 2:
            raise Blocked("need two research items")
        x, y = available[:2]
        expected = initial.copy()
        for d, item in ((a,x),(b,y),(b,x),(a,y)):
            toggle(d, item)
            expected ^= {item}
            wait(lambda: marked(a) == marked(b) == expected, ("marks", expected))
        check([c(d,"research")["cur"] for d in (a,b)] == [r["cur"] for r in states], "started research")
    finally:
        for d in (a,b):
            call(d,"vin off")
            if call(d,"rpanel").get("rwin"):
                call(d,"rpanel toggle")
    return x,y


def workers(a, b):
    last = []
    def sample():
        u, v = ids(a,"Unemployed"), ids(b,"Unemployed")
        x, y = c(a,"ucommon"), c(b,"ucommon")
        mapped = wire(b, v)
        last[:] = [len(u),len(v),x["workers"],y["workers"],sorted(u ^ mapped)[:5],x.get("unemp"),y.get("unemp")]
        return u and u == mapped and x["workers"] == y["workers"] > 0 and x["unemp"] == y["unemp"] > 0  # game counter may differ from the component count (parity2: 13 ids, unemp 12 on both)
    wait(sample, last, 12)
    time.sleep(1.2)
    wait(sample, last)
    return last


# All probes return observations. Only NEEDS evaluates parity.
def centre(d):
    vals = c(d, "buildinfo").get("camground", "").replace(",", ".").split()
    if len(vals) != 2:
        raise Blocked("no camera ground point")
    return tuple(round(float(x), 1) for x in vals)


def aim(d, x, z, spell=False):
    for cmd in (("uicursor", "ground", "umouse") if spell else ("uicursor", "ground")):
        c(d, f"{cmd} {x:.1f} {z:.1f}")
    time.sleep(.25)


def leave(d, spell=False):
    call(d, "cmd SpellCancelCommand late" if spell else "cmd ConstructionCancelTotalCommand late")
    time.sleep(.3)
    for cmd in (("ground", "uicursor", "umouse") if spell else ("ground", "uicursor")):
        call(d, cmd + " off")


def preview(d, obj):
    c(d, f"cmd ConstructionSelectCommand param {obj}")
    if not until(lambda: c(d, "pbuild state")["obj"] == obj, 2, .15):
        raise Blocked(f"unavailable building {obj}")


def spot(d, origin, radii, obj=None, avoid=None):
    last = None
    skipped = 0
    for r in radii:
        for i in range(8):
            x = round(origin[0] + r * math.cos(i*math.pi/4), 1)
            z = round(origin[1] + r * math.sin(i*math.pi/4), 1)
            if avoid and avoid(x, z):
                skipped += 1
                continue
            aim(d, x, z)
            info = c(d, "buildinfo")
            cur = c(d, "pbuild state")["cursor"]
            last = (x, z, {k: info.get(k) for k in ("obj","allowed","resources","camground")}, cur)
            if cur is None and obj == 171:  # wall preview has no single cursor (parity5): use the aimed point
                cur = {"x": x, "z": z}
            if (cur and (obj is None or info["obj"] == obj)
                    and str(info["allowed"]).lower() == str(info["resources"]).lower() == "true"
                    and math.hypot(cur["x"]-x, cur["z"]-z) <= 4):
                return cur
    raise Blocked(f"no legal spot for {obj or 'field'}; last {last}; skipped near #118 {skipped}")


# ANALYSE-series87 #119: (x, z) of everything #118 built. In fr01 the first wall point was the #118 guest house.
PLACED = []


def near_placed(points, dist=10):
    return any(math.hypot(px-qx, pz-qz) < dist for qx,qz in PLACED for px,pz in points)


def wall(a, b):
    c(a, "res 5000")
    x, z = centre(b)
    def state():
        return c(b, "pbuild wall")
    # keep all three corners (x,z), (x+6,z), (x+6,z+6) at least 10 m from the #118 buildings
    avoid = (lambda px,pz: near_placed(((px,pz),(px+6,pz),(px+6,pz+6)))) if PLACED else None
    radii = (14,22,30,38,46) if PLACED else (14,22,30)
    try:
        preview(b, 171)
        start = state()
        check(start["corners"] == 0, start)
        before = set(c(a, "pbuild wall")["pieces"])
        first = spot(b, (x,z), radii, 171, avoid)
        print("119 first point", first, "avoid", PLACED, flush=True)
        x,z = first["x"],first["z"]
        log = Mark()
        for i, (px,pz) in enumerate(((x,z),(x+6,z),(x+6,z+6)), 1):
            aim(b,px,pz)
            if str(c(b,"buildinfo")["allowed"]).lower() != "true":
                raise Blocked("wall path obstructed")
            c(b,"cmd ConstructionBuildCommand late")
            wait(lambda: state()["corners"] == i, f"missing corner {i}", 3)
        full = state()
        print("119 full before undo", {k: full.get(k) for k in ("corners","points","preview","obj","dropLine","frame")}, flush=True)
        c(b, "cmd ConstructionCancelCommand late")
        wait(lambda: state()["corners"] == 2, "undo failed")
        undo = state()
        check(undo["points"] == full["points"][:2], undo)
        aim(b, *undo["points"][-1])
        time.sleep(2.05)
        c(b, "cmd ConstructionBuildCommand late")
        closed = wait(lambda: (s if (s := state())["corners"] == 0 else None), "line did not close", 3)
        c(b, "cmd ConstructionBuildCommand late")
        follow = until(lambda: (s if (s := state())["frame"] > closed["frame"] else None), .4, .01)
        if not follow or follow["now"] - closed["now"] >= .4:
            raise Blocked("follow-up missed the suppression window")
        check(log.wait("A", "host built guest wall ", 10), "no host wall commit")
        wait(lambda: set(c(a,"pbuild wall")["pieces"]) - before, "no new wall sections")
        wait(lambda: state()["preview"] <= start["preview"] and state()["dropLine"] == 0, "wall still present")
        end = state()
        sends = len(log.since("B","guest -> host wall: "))
        check(sends >= 1, "wall send missing in guest log")
        return dict(corners=[full["corners"],undo["corners"],closed["corners"]],
                    commits=len(log.since("A","host built guest wall ")),
                    extra=max(follow["corners"], end["corners"], sends-1),
                    preview=end["preview"]-start["preview"])
    finally:
        leave(b)


def houses(d):
    r = c(d,"bldstate 91 4096")
    check(r["count"] == len(r["b"]), "truncated house list")
    return {e["hid"]: e for e in r["b"]}


def build_house(a,b,origin):
    old = set(houses(a))
    try:
        preview(b,91)
        p = spot(b,origin,(14,22,30),91)
        c(b,"cmd ConstructionBuildCommand late")
        new = wait(lambda: set(houses(a)) - old, "guest house missing", 12)
        check(len(new) == 1, new)
        key = next(iter(new))
        wait(lambda: key in houses(b), "guest house not mirrored")
        for d in (a,b):
            h = houses(d)[key]
            check(math.hypot(h["x"]-p["x"], h["z"]-p["z"]) < 1, (p,h))
        return new
    finally:
        leave(b)


def farm(a,b):
    objs = c(a, "bldobj Farm 0 600")["objs"]
    if not objs:
        raise Blocked("no Farm prefab in 0..600")
    c(a, "res 5000")
    origin = centre(a)
    def state():
        return c(a, "pbuild farm")
    base = set(state()["farms"])
    try:
        for obj in objs:
            try:
                preview(a, obj)
                anchor = spot(a, origin, (16,24,32), obj)
                break
            except Blocked:
                leave(a)
        else:
            raise Blocked("no placeable Farm prefab")
        c(a,"cmd ConstructionBuildCommand late")
        wait(lambda: state().get("farm",{}).get("placingFields"), "no field preview")
        spot(a, (anchor["x"],anchor["z"]), tuple(range(4,26,2)))  # parity5: 5/8/11 m all blocked
        c(a,"cmd ConstructionBuildCommand late")
        before = until(lambda: (f if (f := state().get("farm",{})).get("fields") else None), 3,.15)
        if not before or not before["placingFields"] or not all(before["fields"]):
            raise Blocked("need partial farm with at least one committed field")
        if not before.get("anchor") or "angle" not in before["anchor"]:
            raise Blocked("no farm orientation")
        log = Mark()
        # Build on the other side of the centre, away from the host-only preview.
        opposite = (2*origin[0]-anchor["x"], 2*origin[1]-anchor["z"])
        placed = build_house(a,b,opposite)
        check(log.since("A","host is placing a farm"), "no host farm handoff")
        def restored():
            s = state()
            f = s.get("farm",{})
            return s if (not s["replaying"] and f.get("placingFields") and
                         len(f["fields"]) == len(before["fields"])) else None
        after = wait(restored, "host farm not resumed", 16)
        return dict(before=before, after=after["farm"], newFarms=len(set(after["farms"])-base), guestPlaced=len(placed))
    finally:
        leave(a)


def priority(a,b):
    def q(d):
        return c(d,"pqueue list")
    if len(q(a)["ids"]) < 2:
        c(a,"res 5000")
        for _ in range(2):
            build_house(a,b,centre(b))
            if len(q(a)["ids"]) >= 2:
                break
    before = q(a)["ids"]
    if len(before) < 2:
        raise Blocked("need two concurrent construction sites")
    check("null" not in before and len(set(before)) == len(before), before)
    g = wait(lambda: (v if (v := q(b))["ids"] == before else None), "initial queue mismatch")
    try:
        select(b,g["local"][1])
        check(c(b,"usel")["wire"] == [before[1]], "wrong selected site")
        check(q(a)["ids"] == before, "queue changed during selection")
        c(b,"cmd BuildingQueueUpCommand late")
        want = [before[1],before[0]] + before[2:]
        wait(lambda: q(a)["ids"] == q(b)["ids"] == want, "queue promotion not mirrored")
        return dict(before=before,host=q(a)["ids"],guest=q(b)["ids"])
    finally:
        select(b)


def spells(a,b):
    t0 = time.time()  # parity7-9: the host's obeliskLevel of a spawned obelisk stays 0 for a while (guest 3)
    if not until(lambda: all(c(d,"spellstate")["obeliskLevel"] for d in (a,b)), 150, 2):
        raise Blocked("need an unlocked obelisk on both sides")
    print(f"obelisk level on both after {time.time()-t0:.0f} s", flush=True)
    c(a,"res 900 Souls")
    time.sleep(.8)
    return centre(b)


def repeat_cast(a,b):
    x,z = spells(a,b)
    def state(d):
        return c(d,"pcast repeat")
    if any(state(d)["target"] <= 0 for d in (a,b)):
        raise Blocked("no heal final-target prefab")
    targets = [[round(x+dx,1),z] for dx in (-5,5)]
    seen = {d:{h["id"] for h in state(d)["hits"]} for d in (a,b)}
    hits = {d:[] for d in (a,b)}
    log = Mark()
    try:
        aim(b,*targets[0],spell=True)
        c(b,"cmd SpellTypeChangeCommand param 2 late")
        if not until(lambda: state(b)["active"] == 2, 4,.2):
            raise Blocked("heal unavailable")
        for i,pt in enumerate(targets):
            aim(b,*pt,spell=True)
            c(b,"cmd SpellCastCommand late")
            def observe():
                for d in (a,b):
                    for h in state(d)["hits"]:
                        if h["id"] not in seen[d]:
                            hits[d].append(h)
                            seen[d].add(h["id"])
                return all(len(hits[d]) > i for d in (a,b))
            check(until(observe,5,.04), ("missing heal",pt,list(hits.values())))
            check(hits[a][i]["id"] == hits[b][i]["id"], "different heal identities")
            if i == 0:
                active = state(b)["active"] == 2
        time.sleep(.25)
        observe()
        def points(d):
            return [[round(h["x"],1),round(h["z"],1)] for h in hits[d]]
        first = points(b)
        time.sleep(1.0)
        final = {d:{h["id"]:h for h in state(d)["hits"]} for d in (a,b)}
        for d in (a,b):  # positions after the mirror settled; the first sample can predate the guest's position update
            hits[d] = [final[d].get(h["id"],h) for h in hits[d]]
        return dict(selections=len(log.since("B","test api: SpellTypeChangeCommand ")), activeAfterFirst=active,
                    targets=targets,hostHits=points(a),guestHits=points(b),guestFirstSeen=first)
    finally:
        leave(b,True)


def rays(a,b):
    x,z = spells(a,b)
    def state():
        return c(a,"pcast rays")
    def pair(s):
        return [s["rays"] == 1,s["guestRay"]]
    if state()["rays"] or state()["guestRay"] or state()["hostTraces"]:
        raise Blocked("pre-existing ray or trace")
    try:
        for d,dx in ((a,-6),(b,6)):
            aim(d,x+dx,z,True)
            c(d,"cmd SpellTypeChangeCommand param 6 late")
            if not until(lambda: c(d,"spellstate")["active"] == 6, 3,.12):
                raise Blocked("death ray unavailable")
            c(d,"cmd SpellCastCommand late")
            wait(lambda: pair(state())[int(d is b)], "ray missing", 4)
        s = state()
        check(pair(s)==[True,True] and len(s["hostTraces"]) == 1 and s["guestTrace"]!="null",s)
        traces = s["hostTraces"]+[s["guestTrace"]]
        clk = [c(d,"sessiontime").get("t") for d in (a,b)]  # 2026-12-18: zs09/zs90 ticks 0/0 = clock stood?
        if not clk[0] or abs(clk[0]-c(a,"sessiontime").get("t",0)) < 1e-6: c(a,"timecmd 3"); time.sleep(.5)
        print("#126 clock", clk, [c(d,"sessiontime").get("t") for d in (a,b)], flush=True)
        ticks = [0,0]; tl = []
        deadline = time.monotonic()+6
        while min(ticks)<2 and time.monotonic()<deadline:
            n = state()
            check(pair(n)==[True,True] and n["hostTraces"]+[n["guestTrace"]]==traces,n)
            tl.append((round(n.get("hostTimer",-1),3),round(n.get("guestTimer",-1),3)))
            for i,key in enumerate(("hostTimer","guestTimer")):
                if n[key] > s[key]+.0001:
                    ticks[i]+=1
            s = n
        c(b,"cmd SpellCancelCommand late")
        wait(lambda: not state()["guestRay"], "guest stop", 2)
        after = pair(state())
        c(a,"cmd SpellCancelCommand late")
        wait(lambda: state()["rays"]==0, "host stop", 3)
        return dict(traceIds=traces,ticksA=ticks[0],ticksB=ticks[1],afterStop=after,end=pair(state()),timers=tl[:12])
    finally:
        for d in (b,a):
            leave(d,True)


def conflict(a,b,items):
    def read(d):
        return c(d,"pmarks state")
    initial = read(a)
    check(read(b)["ids"] == initial["ids"] and read(b)["seq"] == initial["seq"], "initial mark state")
    cmd = f"pmarks conflict {initial['seq']+1} {items[0]} {items[1]} dropFirst"
    try:
        h = c(a,cmd)
        g = c(b,cmd)
        check(h["ids"] == sorted(initial["ids"]+[int(items[0])]) and
              g["ids"] == sorted(initial["ids"]+[int(items[1])]), "wrong conflict fixture")
        time.sleep(.5)
        check(read(b)["ids"] == g["ids"] and read(a)["ids"] == h["ids"], "premature resolution")
        def solved():
            s = read(b)
            return s if s["ids"] == h["ids"] else None
        final = wait(solved,"no host retry",5)
        now = read(a)
        check(now["resend"] > h["resend"] and now["seq"] == final["seq"] == h["seq"], "no equal-seq repeat")
        return dict(seqA=h["seq"],seqB=g["seq"],a=h["ids"],b=g["ids"],finalA=now["ids"],
                    finalB=final["ids"],retrySeconds=now["now"]-h["now"])
    finally:
        c(a,"pmarks restore")
        wait(lambda: read(a)["ids"] == read(b)["ids"] == initial["ids"],"mark restore")


def silence(a,b):
    def state():
        return c(a,"prwin state")
    if ss(b)["transport"]!="Transport" or state()["own"] or c(b,"prwin state")["own"]:
        raise Blocked("need TCP with both research windows closed")
    t = state()["clock"]
    if not until(lambda: state()["clock"]>t, 3,.15):
        raise Blocked("host clock not running")
    def opened():
        s = state()
        return s if s["guestOpen"] and s["connected"] else None
    def closed():
        s = state()
        return s if not s["guestOpen"] else None
    try:
        c(b,"rpanel toggle")
        first = wait(opened,"guest window not reported")
        stamps = [first["last"]]
        for _ in range(2):
            wait(lambda: state()["last"] > stamps[-1], "missing rwin heartbeat", 4)
            stamps.append(state()["last"])
        check(abs(state()["clock"]-first["clock"]) < .25, "research failed to pause")
        c(b,"prwin mute on")
        release = wait(closed,"no silence release",8)
        check(release["connected"] and release["last"]==stamps[-1] and c(b,"prwin state")["own"],
              "unexpected close, disconnect or intervening heartbeat")
        delta = wait(lambda: max(0,state()["clock"]-release["clock"]), "clock did not resume",3)
        c(b,"prwin mute off")
        wait(opened,"guest reports did not resume")
        # A fresh opening separates the disconnect trial from the silence trial.
        c(b,"rpanel toggle")
        wait(closed,"close before disconnect trial")
        c(b,"rpanel toggle")
        before = wait(opened,"second opening")
        conn = ss(a)["connection"]
        c(b,"sessdrop")
        end = wait(closed,"no disconnect release",6)
        check(not end["connected"] or ss(a)["connection"] != conn, "no observed link change")
        return dict(intervals=[y-x for x,y in zip(stamps,stamps[1:])],
                    silenceRelease=release["now"]-release["last"],disconnectRelease=end["now"]-before["now"],
                    clockDelta=delta)
    finally:
        call(b,"prwin mute off")
        if call(b,"rpanel").get("rwin"):
            call(b,"rpanel toggle")


def steam_failure(a,b):
    tag = "parity"+str(time.monotonic_ns())
    reason = 900000 + time.monotonic_ns()%100000
    log = Mark()
    data = c(a,f"psteam failure {reason} {tag}")
    if data.get("blocked"):
        raise Blocked(data["blocked"])
    lines = log.wait("A", "steam transport: session failed .*"+tag, 3)
    check(len(lines)==1, ("missing or duplicate session-failed log",lines))
    return dict(reason=reason,debug=tag,log=lines[0])


def p2(d,cmd):
    r = call(d,"p2"+cmd)
    if r.get("blocked"):
        raise Blocked(r["blocked"])
    if "unknown command" in (r.get("error") or "").lower():
        raise Blocked("register TestApiParity2 in TestApiExt")
    check(r.get("ok") and not r.get("failure"), (cmd,r))
    return r


def rotation_trial(a,b):
    def angle(d):
        return (p2(d,"build state").get("cursor") or {}).get("angle")
    def turn(d,key):
        old = angle(d)
        p2(d,"build "+key)
        return wait(lambda: (v if (v := angle(d)) and v != old else None), "preview did not turn")
    def placed(d):
        return {x["id"]:x for x in p2(d,"build placed")["placed"]}
    def fields(d,key):
        parts = placed(d).get(key,{}).get("fields",[])
        return sorted((p["x"],p["z"],p.get("angle")) for p in parts if p)
    c(a,"res 5000")
    origin = centre(b)
    try:
        preview(a,91)
        aim(a,origin[0]-12,origin[1]-12)
        host_before = angle(a)
        preview(b,91)
        start = angle(b)
        if not host_before or not start:
            raise Blocked("house preview lacks orientation")
        q = turn(b,"q")
        e = turn(b,"e")
        check(turn(b,"q")==q,"rotation not reproducible")
        spot(b,origin,(14,22,30,38),91)
        old = set(placed(a))
        c(b,"cmd ConstructionBuildCommand late")
        key, = wait(lambda: set(placed(a))-old,"no rotated house",15)
        wait(lambda: key in placed(b) and not p2(a,"build state")["busy"] and angle(a), "host preview restore",12)
        ha,ga,after = placed(a)[key].get("angle"),placed(b)[key].get("angle"),angle(a)
        check(ha==ga==q and after==host_before,(q,ha,ga,host_before,after))
        qa,qb = (placed(d)[key].get("rot") for d in (a,b))
        check(qa and qb and abs(sum(x*y for x,y in zip(qa,qb)))>.9999,("rotation",qa,qb))
    finally:
        leave(b)
        leave(a)
    farms = c(b,"bldobj Farm 0 600")["objs"]
    if not farms:
        raise Blocked("house turned, no farm prefab")
    try:
        obj = 89 if 89 in farms else farms[0]
        preview(b,obj)
        turn(b,"q")
        # ANALYSE-par2a 118 Farm: farm 89 needs the yard plus five fields; sandbox:0 has six confirmed points (vfxr2/sbn6)
        yard, targets = ((15.1,-31.3),[(28.9,-9.4),(39.8,-30.9),(-3.8,-41.4),(19.4,-49.4),(43.5,8.5)]) \
            if SAVE.startswith("sandbox:") else (None,[])
        def allowed():
            return str(c(b,"buildinfo").get("allowed")).lower()=="true"
        anchor = None
        if yard:
            aim(b,*yard)
            if until(allowed,2,.2):
                anchor = {"x":yard[0],"z":yard[1],"angle":angle(b)}
        if anchor is None:
            anchor = spot(b,origin,(19,27,35,43),obj)
        old = set(placed(a))
        log = Mark()
        c(b,"cmd ConstructionBuildCommand late")
        wait(lambda: c(b,"pbuild farm").get("farm",{}).get("placingFields"),"no farm fields")
        def count():
            return len((c(b,"pbuild farm").get("farm") or {}).get("fields",[]))
        def sent_farm():
            return log.since("B","guest -> host farm:")
        def click(x,z):
            aim(b,x,z)
            if not until(allowed,.8,.2):
                return False
            before = count()
            c(b,"cmd ConstructionBuildCommand late")
            return bool(until(lambda: sent_farm() or count()>before,3,.2))
        # ANALYSE-par2a z14s Rest #118: no fixed points. After each new field reread anchor + fields from pbuild farm,
        # rebuild a 5 m grid around every one, re-allow rejected positions per field count, log refused cells.
        def starts():
            f = c(b,"pbuild farm").get("farm") or {}
            return [(p["x"],p["z"]) for p in [f.get("anchor")]+list(f.get("fields") or []) if p]
        attempts, rejected, last_n = 0, set(), -1
        while not sent_farm() and attempts < 600:
            n = count()
            if n != last_n:
                rejected, last_n = set(), n
            pts = starts() or [(anchor["x"],anchor["z"])]
            cand = sorted({(round(px+dx,1),round(pz+dz,1)) for px,pz in pts for dx in range(-25,26,5) for dz in range(-25,26,5) if dx or dz} - rejected,
                          key=lambda q: abs(min(math.hypot(q[0]-px,q[1]-pz) for px,pz in pts)-20))
            progressed = False
            for x,z in cand:
                if sent_farm() or attempts >= 600:
                    break
                attempts += 1
                aim(b,x,z)
                if not until(allowed,.8,.2):
                    rejected.add((x,z))
                    if attempts <= 6 or attempts % 15 == 0:
                        bi = c(b,"buildinfo"); cl = call(b,"p2cells")
                        print("118 refused", attempts, (x,z), "fields", n, "cursor", bi.get("cursor"), "allowed", bi.get("allowed"),
                              "res", bi.get("resources"), "cells", cl.get("cells"), "bad", (cl.get("bad") or [])[:6], flush=True)
                    continue
                before = count()
                c(b,"cmd ConstructionBuildCommand late")
                if until(lambda: sent_farm() or count()>before,3,.2):
                    print("118 field", n+1, (x,z), "attempt", attempts, flush=True)
                    progressed = True
                    break
                rejected.add((x,z))
            if not progressed:
                break
        print("118 search end attempts", attempts, "fields", count(), "sent", bool(sent_farm()), flush=True)
        if not log.wait("B","guest -> host farm:",2):
            raise Blocked("no complete farm in the available field area")
        import json
        sent = json.loads(log.since("B","guest -> host farm:")[-1].split("guest -> host farm:",1)[1])
        n = len(sent["pts"])-1
        check(n>0 and sent["pts"][0].get("or")==anchor["angle"],"farm rotation missing on wire")
        def found():
            return next((k for k,v in placed(a).items() if k not in old and v["obj"]==obj and "fields" in v),None)
        farm_id = wait(found,"missing host farm",25)
        wait(lambda: len(fields(a,farm_id))==len(fields(b,farm_id))==n,"farm fields not mirrored",18)
        check(placed(a)[farm_id].get("angle")==placed(b)[farm_id].get("angle")==anchor["angle"],"wrong farm angle")
        return dict(start=start,q=q,e=e,hostBefore=host_before,hostAfter=after,hostAngle=ha,guestAngle=ga,
                    hostFields=fields(a,farm_id),guestFields=fields(b,farm_id))
    finally:
        leave(b)


def rotation(a,b):
    # ANALYSE-series87 #119: remember every building, site and farm field #118 adds (also when #118 fails)
    def sites():
        return {e["hid"]:(e["x"],e["z"]) for e in c(a,"bldstate -1 4096")["b"]}
    def poses():
        out = {}
        for v in p2(a,"build placed")["placed"]:
            out[v["id"]] = [(v["x"],v["z"])] + [(f["x"],f["z"]) for f in v.get("fields") or [] if f]
        return out
    old = {}
    for name,fn in (("sites",sites),("placed",poses)):
        try:
            old[name] = fn()
        except Exception as ex:
            print("118 baseline", name, "unavailable:", ex, flush=True)
    try:
        return rotation_trial(a,b)
    finally:
        for name,fn in (("sites",sites),("placed",poses)):
            if name not in old:
                continue
            try:
                for k,v in fn().items():
                    if k not in old[name]:
                        PLACED.extend(v if name=="placed" else [v])
            except Exception as ex:
                print("118 new", name, "unavailable:", ex, flush=True)
        print("118 placed (avoided by #119)", PLACED, flush=True)


def formation_state(a,b):
    def state(d):
        return p2(d,"formation")
    def clean(arr):
        return [v for v in arr if v>0]
    def presets(s):
        return {p["index"]:clean(p["order"]) for p in s["presets"] if p["index"]>=0 and clean(p["order"])}
    def orders():
        return [clean(state(d)["order"]) for d in (a,b)]
    first,other = state(a),state(b)
    host,guest = presets(first),presets(other)
    shared = {k:v for k,v in host.items() if guest.get(k)==v}
    groups = {}
    for u in c(b,"uarmy 1000")["units"]:
        groups.setdefault(u["obj"],[]).append(u)
    group = max(groups.values(),key=len,default=[])[:8]
    if len(group)<2:
        raise Blocked("need two units of the same type")
    select(b)
    baseline,expected,actual,missing = [],[],[],[]
    try:
        for unit in group:
            c(b,f"tag {unit['id']} + Selected")
        c(b,"selupd")
        wait(lambda: len(c(b,"usel")["ids"])==len(group),"formation selection")
        # UI action 133 loads a preset for both reorder and preset selection. Test
        # the distinct legacy order command separately; no credit for a no-op.
        # ANALYSE-par2a "124 Preset": two temporary in-memory presets on both sides, restored in finally.
        # 6.7 sends ApplyFormationPresetCommand for both UI actions (reorder + preset); the old order command has no consumer.
        aa,bb = [p2(d,"formation seed") for d in (a,b)]
        plan = presets(aa)
        if plan!=presets(bb) or set(plan)!={0,1} or plan[0]==plan[1] or orders()!=[plan[0],plan[0]]:
            raise Blocked(f"no matching full formation baseline {plan} {presets(bb)} {orders()}")
        for idx in (1,0):
            before = orders()
            c(b,f"cmd ApplyFormationPresetCommand param {idx} late")
            wait(lambda: clean(state(a)["order"])==plan[idx], f"host preset {idx}", 4)
            after = orders()
            print("124 preset", idx, "A/B", after, flush=True)
            baseline.append(before[0])
            expected.append(plan[idx])
            actual.append(after)
        x,z = centre(b)
        c(b,f"udrag start {x} {z} {x+9} {z+3} frames 240")
        time.sleep(.5)
        for key,cmd in (("density","UpdateFormationDensityCommand"),("factor","UpdateFormationFactorCommand")):
            before = state(a)
            other = state(b)
            if before[key]!=other[key]:
                raise Blocked(f"different initial {key}: {before[key]} vs {other[key]}")
            param = 1 if key=="density" and before[key]>.5 else 0
            if key=="density":
                goal = min(1,max(0,before[key]+before["step"]*(-1 if param else 1)))
            else:
                fx,fy = before[key]
                if fy<=0:
                    raise Blocked("no initial formation factor")
                n = len(group)
                size = max(1,min(n,math.ceil(fx*math.sqrt(n/fy))))
                goal = [size%n+1,n]
            if goal==before[key]:
                raise Blocked("no distinct "+key+" target")
            c(b,f"cmd {cmd} param {param} late")
            # ANALYSE-par2a #124: the step runs in the host's UnitCommandSystem (FightGroup is off on the guest),
            # so check the host per step; the guest container stays local (logged, not compared)
            wait(lambda: abs(state(a)[key]-goal)<1e-4 if key=="density" else state(a)[key]==goal,
                 f"host formation step {key}: goal {goal}, host {state(a)[key]}",4)
            after = [state(d)[key] for d in (a,b)]
            print("formation step", key, "goal", goal, "host/guest", after, flush=True)
            baseline.append(before[key])
            expected.append(goal)
            actual.append(after)
        if missing:
            raise Blocked(", ".join(missing)+f"; verified density/factor {actual[-2:]}")
        return dict(before=baseline,expected=expected,host=[x[0] for x in actual],guest=[x[1] for x in actual])
    finally:
        restored = [call(d,"p2formation restore") for d in (a,b)]
        print("124 restore", restored, flush=True)
        if call(b,"udrag state").get("on"):
            call(b,"udrag stop")
            time.sleep(.5)
        select(b)


def save_route(a,b):
    name = "sesstestp2"+str(time.monotonic_ns())
    try:
        for d in (a,b):
            p2(d,"save arm "+name)
        wait(lambda: p2(a,"save state")["ready"],"host observer not installed")
        p2(b,"save auto")
        manual = p2(b,"save manual")
        held = wait(lambda: (r if name in (r:=p2(a,"save state"))["sent"] else None),"manual save not routed")
        check(not held["released"] and not held["writes"] and manual["uiEnded"]>0, ("premature write",held,manual))
        release = p2(a,"save release")
        host = wait(lambda: (r if (r:=p2(a,"save state"))["files"] else None),"host save incomplete",35)
        guest = p2(b,"save state")
        return dict(name=name,autoSent=held["sent"].count(name+"auto"),guestWrites=guest["writes"],
                    manualSent=[s for s in held["sent"] if s==name],uiEnded=manual["uiEnded"],
                    hostReleased=release["released"],hostFiles=host["files"])
    finally:
        for d in (a,b):
            call(d,"p2save off")


def join_timing(a,b):
    try:
        first = p2(a,"join begin sesstestp2"+str(time.monotonic_ns()))
        check(first["requests"]==1 and first["unstick"]<0,first)
        def elapsed(t):
            wait(lambda: p2(a,"join state")["since"] >= t,"join timer",t+6)
        elapsed(17)
        check(p2(a,"join retry")["requests"]==1,"retry too early")
        elapsed(18)
        wait(lambda: p2(a,"join retry")["requests"]==2,"no retry",5)
        wait(lambda: p2(a,"join state")["saved"],"retried save not written",9)
        elapsed(28)
        check(p2(a,"join unstick")["unstick"]<0,"writer reset too early")
        wait(lambda: p2(a,"join unstick")["unstick"]>=0,"writer remained stuck",5)
        end = p2(a,"join state")
        return dict(clock=first["clock"],foreignPending=first["foreignPending"],requests=end["requests"],
                    retry=end["retry"],unstick=end["unstick"],saved=end["saved"])
    finally:
        call(a,"p2join off")


def rejoin_settled(a,b,secs=90):
    # ANALYSE-series87 #133: after the #129 TCP drop the guest leaves its game and rejoins by itself.
    # Wait until that rejoin is finished so the next rows do not race it.
    def ready():
        x,y = ss(a),ss(b)
        return x.get("guestReady") and y.get("puppetActive") and not y.get("pending") and y.get("scene")=="GameWorld"
    until(lambda: not ready(), 10, .25)  # the old world may still look ready right after the drop
    wait(ready,("rejoin after #129",ss(a),ss(b)),secs)
    time.sleep(3)
    wait(ready,("rejoin not stable after #129",ss(a),ss(b)),secs)
    t = clock(b)
    wait(lambda: clock(b) > t, "guest clock stopped after rejoin", 12)


def tomenu(d, secs=20):
    # fw42 (z14w): right after a load UIViewManager.QuitToMenu can throw an NRE because the game UI
    # is not built yet. Fixture precondition only: retry that exact NRE until the UI exists.
    end = time.time() + secs
    while True:
        r = call(d, "tomenu")
        err = str((r or {}).get("error") or "")
        if "UIViewManager.QuitToMenu" in err and time.time() < end:
            print("tomenu: game UI not ready yet, retry", flush=True)
            time.sleep(1)
            continue
        check(r and not r.get("dead") and r.get("ok", True) and not r.get("error"), ("tomenu", r))
        return r


def menu_pair(a,b):
    # ANALYSE-series87 #133: a side can show MainMenu in the middle of a rejoin and load into GameWorld again.
    # Require both sides in MainMenu, check again after 3 s, resend tomenu to a side that went back (max 3 times).
    for attempt in range(4):
        for d in (b,a):
            if ss(d).get("scene") == "GameWorld":
                tomenu(d)
            wait(lambda: ss(d).get("scene")=="MainMenu","menu",90)
        time.sleep(3)
        back = {n:s for n,d in (("A",a),("B",b)) if (s := ss(d)).get("scene") != "MainMenu"}
        if not back:
            return
        print("menu_pair: not stable in MainMenu", attempt+1,
              {n:{k:s.get(k) for k in ("scene","page","pending")} for n,s in back.items()}, flush=True)
    check(False, ("no stable MainMenu on both sides after 3 tomenu resends", back))


def click_through(a,b):
    menu_pair(a,b)
    samples = []
    for d in (a,b):
        def sample(op="state"):
            def done():
                s = p2(d,"menu "+op)
                return s if "delta" in s else None
            return wait(done,"missing frame "+op,4)
        c(d,"vin on")
        try:
            # MainMenu can be the active scene before EventSystem.current exists.
            # Only wait on the fixture precondition. Never retry a click or an assertion.
            # ANALYSE-series87 #133: report scene/page/pending; a side back in GameWorld gets one tomenu (fixture only)
            idle = {"last": None, "tomenu": 0}
            def arm_when_ready():
                r = call(d,"p2menu arm")
                if r.get("error") == "p2menu: need idle menu":
                    s = ss(d)
                    idle["last"] = {k:s.get(k) for k in ("scene","page","pending")}
                    if s.get("scene") == "GameWorld" and not idle["tomenu"]:
                        idle["tomenu"] = 1
                        print("133 arm: side back in GameWorld, tomenu", tomenu(d).get("ok"), flush=True)
                    return None
                check(r.get("ok") and not r.get("failure") and not r.get("blocked"), ("menu arm",r))
                return r
            wait(arm_when_ready,("menu did not become idle",idle),30)
            time.sleep(.3)
            trial = [sample()]
            c(d,"coopui press CO-OP-SEITE")
            wait(lambda: c(d,"uimenu")["page"],"page did not open")
            time.sleep(.3)
            trial.append(sample())
            c(d,"vin key down Escape")
            esc = sample("esc")
            check(esc["sampleFrame"]==esc["esc"]+1,esc)
            trial.append(esc)
            c(d,"vin key up Escape")
            wait(lambda: not c(d,"uimenu")["page"] and "menublock=false" in c(d,"uimenu")["state"].lower(),"menu did not release")
            time.sleep(.3)
            trial.append(sample())
            sample_set = dict(eventEnabled=[v["enabled"] for v in trial],clickDelta=[v["delta"] for v in trial])
            check(NEEDS[133][2](sample_set),sample_set)
            samples.append(sample_set)
        finally:
            call(d,"vin key up Escape")
            call(d,"vin off")
            call(d,"p2menu off")
    return dict(**samples[0],guest=samples[1])


def edit_code(a,b):
    return p2(b,"edit")


def endless_end(a,b):
    if not SAVE.startswith("endless:"):
        raise Blocked("requires a fresh endless:<id> test, ends that run")
    # ANALYSE-series87 #137: fr04 armed 0.5 s after the guest keyframe; the guest's endless HUD start-up
    # then counted one UpdateData. Settle the guest world first.
    if not until(lambda: ss(a).get("guestReady") and ss(b).get("puppetActive"), 60, .5):
        raise Blocked("run #137 separately with a connected guest")
    t = clock(b)
    wait(lambda: clock(b) > t, "guest clock not advancing before #137", 12)
    time.sleep(5)
    def states():
        return [p2(d,"end state") for d in (a,b)]
    try:
        start = [p2(d,"end arm") for d in (a,b)]
        time.sleep(2)
        early = states()
        if any(s["endCalls"] or s["endlessCalls"] for s in early):
            print("137 counters non-zero before the kills, arming again", early, flush=True)
            start = [p2(d,"end arm") for d in (a,b)]
        check(start[0]["kills"]==start[1]["kills"],start)
        candidates = p2(a,"end targets")["ids"]
        if len(candidates)<3:
            raise Blocked("need three living enemies in endless mode")
        for e in candidates[:3]:
            c(a,f"set {e} Health currentHealth 0")
        target = start[0]["kills"]+3
        wait(lambda: all(s["kills"]==target for s in states()),"three kills not counted/mirrored",12)
        before_end = states()
        check(all(s["armed"] and s["endCalls"]==s["endlessCalls"]==0 for s in before_end),before_end)
        c(a,"endmission lose")
        wait(lambda: all(s["endCalls"] and s["endlessCalls"] for s in states()),"missing end call",15)
        time.sleep(1)
        end = states()
        print("137 SaveCurrentData prefix", [s["sinkCalls"] for s in end], flush=True)  # diagnostic (ANALYSE-par2a)
        return dict(hostDelta=before_end[0]["kills"]-start[0]["kills"],guestDelta=before_end[1]["kills"]-start[1]["kills"],
                    endCalls=[s["endCalls"] for s in end],endlessCalls=[s["endlessCalls"] for s in end])
    finally:
        for d in (a,b):
            call(d,"p2end off")


def cost_pair(a,b):
    if not SAVE.startswith("sandbox:"):
        raise Blocked("requires sandbox:<preset>")
    x,z = spells(a,b)
    results,hits = [],[]
    def marks(d):
        return {e["id"] for e in c(d,"pcast repeat")["hits"]}
    try:
        for mode,dx in (("paid",-5),("free",5)):
            aim(b,x+dx,z,True)
            if c(b,"pcast repeat")["active"]!=2:
                c(b,"cmd SpellTypeChangeCommand param 2 late")
            if not until(lambda:c(b,"pcast repeat")["active"]==2,4,.1):
                raise Blocked("heal unavailable")
            old = marks(a)|marks(b)
            p2(a,"cast "+mode)
            c(b,"cmd SpellCastCommand late")
            result = wait(lambda: (v if not (v:=p2(a,"cast state"))["pending"] else None),"no guest heal",10)
            check(result["free"]==(mode=="free") and math.hypot(result["x"]-x-dx,result["z"]-z)<.25,result)
            seen = [set(),set()]
            def healed():
                for i,d in enumerate((a,b)):
                    seen[i].update(marks(d)-old)
                return all(seen)
            check(until(healed,6,.05),"heal target not mirrored")
            check(seen[0]==seen[1],("different heal identities",seen))
            hits.append(len(seen[0]))
            results.append(result)
        check(results[0]["cost"]==results[0]["price"]==results[1]["price"],results)
        return dict(hits=hits,paidCost=results[0]["cost"],freeCost=results[1]["cost"])
    finally:
        call(a,"p2cast off")
        leave(b,True)


def packet_life(a,b):
    # ANALYSE-series87 #139: City of Joy and sandbox saves never had combat (raw max all 0)
    if not SAVE.startswith("endless:"):
        raise Blocked("requires endless:<id>")
    used = set()
    for attempt in range(1,4):
        try:
            return life_capture(a,b,used)
        except Blocked as ex:
            # the injected contact arrow did not turn Stuck (fr05, all 480 frames matched): fresh capture,
            # fresh victims and archer target. Other blocks and every assertion are not repeated.
            if attempt == 3 or not str(ex).startswith("contact: no host Fly -> Stuck"):
                raise
            print("139 retry", attempt, "after:", ex, flush=True)
            time.sleep(1)


def life_capture(a,b,used):
    tags = ("DeadInProgress","Dead","DeadProcessed","ProjectileFlyData","ProjectileStuckData")
    def take(d):
        status = p2(d,"life stop")
        data = []
        while len(data)<status["count"]:
            page = p2(d,f"life read {len(data)}")["frames"]
            check(page,"empty snapshot page")
            data.extend(page)
        return data
    try:
        # Capture a prefix on B first. Only the complete interval starting on A counts.
        victims = []
        if SAVE.startswith("endless:"):  # ANALYSE-par2a #139: pick living enemies (same choice as #137), end hook off again
            try:
                p2(a,"end arm"); p2(b,"end arm")
                victims = p2(a,"end targets")["ids"][:3]
                fresh = [v for v in victims if v not in used]  # a retry takes enemies the last try did not use
                if len(fresh) >= 2:
                    victims = fresh
                used.update(victims)
            finally:
                for d in (a,b):
                    call(d,"p2end off")
        # ANALYSE-par2a z14s Rest #139: a living ranged unit and one living enemy kept as attack target
        archer = target = None
        if victims:
            rng = set(ids(a,"RangeUnit"))
            archer = next((u for u in c(a,"uarmy 1000")["units"] if u["id"] in rng), None)
            if not archer or len(victims) < 2:
                raise Blocked(f"need ranged unit and two live enemies (archer {archer}, victims {len(victims)})")
            target = victims.pop()
            select(a, archer["id"])
        p2(b,"life start 900")
        mode = "contact"  # ANALYSE-par2a "139 Stuck": host moves a recorded flight in front of a checked obstacle
        p2(a,f"life start 480 {mode}")
        wait(lambda: p2(a,"life state")["count"]>0,"capture not live")
        if target:
            wait(lambda: p2(b,"life state")["count"]>0,"guest capture not live")
            c(a, f"teleport {target} {archer['x']+12:.1f} {archer['z']:.1f}")
            time.sleep(.15)
            c(a, f"cmd UnitAttackCommand param 0 target {target} late")
            print("139 attack", archer["id"], target, c(a,"uq "+archer["id"]), flush=True)
        for e in victims:
            c(a,f"set {e} Health currentHealth 0")
            time.sleep(.15)
        print("139 victims", victims, flush=True)
        wait(lambda: p2(a,"life state")["done"],"snapshot capture timed out",48)
        host = take(a)
        print("139 host raw max", {t:max((f.get("raw",{}).get(t,0) for f in host),default=0) for t in tags},
              "ids max", {t:max((len(f[t]) for f in host),default=0) for t in tags}, "frames", len(host), flush=True)
        if len(host)<10:
            raise Blocked("no sustained snapshot stream")
        deadline = time.monotonic()+8
        guest = []
        while time.monotonic() < deadline:
            status = p2(b,"life state")
            while len(guest)<status["count"]:
                page = p2(b,f"life read {len(guest)}")["frames"]
                check(page,"empty guest snapshot page")
                guest.extend(page)
            if len(guest)>=len(host) and any(g["hash"]==host[-1]["hash"] for g in guest[len(host)-1:]):
                break
            if status["done"]:
                break
            time.sleep(.1)
        hs,gs = ([f["hash"] for f in seq] for seq in (host,guest))
        offsets = [i for i in range(len(gs)-len(hs)+1) if gs[i:i+len(hs)]==hs]
        if len(offsets)!=1:
            raise Blocked(f"no unique complete snapshot interval, host={len(hs)}, guest={len(gs)}, matches={len(offsets)}")
        matched = guest[offsets[0]:offsets[0]+len(hs)]
        seen = set()
        for i,(h,g) in enumerate(zip(host,matched)):
            for tag in tags:
                check(h[tag]==g[tag],("state mismatch",i,tag,h[tag][:5],g[tag][:5]))
                if h[tag]:
                    seen.add(tag)
        probe = p2(a,"life state").get("probeId")
        print("139 probe", mode, probe or None, flush=True)
        if probe:
            def transition(seq):
                flew = False
                for i,frame in enumerate(seq):
                    fly = probe in frame["ProjectileFlyData"]
                    stuck = probe in frame["ProjectileStuckData"]
                    if flew and stuck and not fly:
                        return i
                    flew |= fly
            idx = transition(host)
            if idx is None:
                raise Blocked(f"{mode}: no host Fly -> Stuck for {probe}")
            check(transition(matched)==idx,("Stuck transition",mode,probe,idx))
            print("139", mode, probe, "matched packet", idx, flush=True)
        elif not any(f["ProjectileStuckData"] for f in host):
            raise Blocked("no eligible flight or obstacle")
        if seen!=set(tags):
            raise Blocked("need active combat with "+", ".join(sorted(set(tags)-seen)))
        # Every sample already compared. Keep the report compact.
        def summary(seq):
            return {k:[len(seq),sum(len(f[k]) for f in seq)] for k in tags}
        return dict(host=summary(host),guest=summary(matched))
    finally:
        for d in (a,b):
            call(d,"p2life off")
        try:
            select(a)
        except Exception:
            pass


def successor(a,b):
    def sites(d):
        return c(d,"bldstate -1 2000")["b"]
    select(b)
    guests = {e["hid"] for e in sites(b) if not e["con"]}
    halls, hallpos = set(), []
    for typ in ("Components.TownHall","Components.TownHallAlternative"):
        for i in (call(a,f"find {typ} 64").get("ids") or "").split():
            halls.add(i)
            pp = call(a,f"pos {i}")
            if pp.get("ok"):
                hallpos.append((pp["x"],pp["z"]))
    def is_hall(e):
        return e["id"] in halls or any(math.hypot(e["x"]-x,e["z"]-z)<1 for x,z in hallpos)
    choices = [e for e in sites(a) if not e["con"] and e["hid"] in guests and (is_hall(e) or e["obj"]==91)]
    choices.sort(key=lambda e: not is_hall(e))
    if not choices:
        raise Blocked("need a completed shared upgradeable house from the initial save")
    fast = str(SAVE).startswith("sandbox")
    try:
        if fast:
            r = call(a,"p2upgrade fast on free")
            print("140 fast", r, flush=True)
            if not r.get("fast"):
                call(a,"p2upgrade fast off")
                fast = False  # sandboxOverride not writable via interop (#138 trace); normal build with timecmd 5
        c(a,"res 5000")
        print("140 refresh", call(a,"p2upgrade refresh"), flush=True)
        time.sleep(.3)
        reasons = []
        for h in choices:
            select(a,h["id"])
            st = until(lambda: (v if (v:=p2(a,"upgrade state "+h["id"]))["ready"] else None),4,.25)
            if not st:
                v = p2(a,"upgrade state "+h["id"])
                reasons.append((h["hid"],"not ready",{k:v.get(k) for k in ("allowed","next","disabled","affordable","upgrading","lack","enough","wood","stone","people")},
                                call(a,"comps "+h["id"]) if not reasons else None))
                continue
            try:
                if is_hall(h):  # ANALYSE-par2a "140 Raycast": guest camera on the hall, the camera ray must hit it first
                    print("140 focus", call(b,"cmd CameraTownHallFocusCommand late"), flush=True)
                    time.sleep(1.2)
                armed = p2(b,"replace arm "+h["hid"])
                print("replace armed", h["hid"], "obj", h["obj"], "hall", is_hall(h), "initial", armed.get("initial"), "ready", st, flush=True)
                break
            except Blocked as ex:
                reasons.append((h["hid"],str(ex)))
        else:
            raise Blocked(str(reasons[:12]))
        before = {e["hid"] for e in sites(a)}
        c(a,"cmd BuildingUpgradeCommand late")
        time.sleep(.6)
        print("140 after cmd", p2(a,"upgrade state "+h["id"]), flush=True)
        select(a)
        def new_id():
            return next((e["hid"] for e in sites(a) if e["hid"]!=h["hid"] and e["obj"]!=h["obj"] and
                         math.hypot(e["x"]-h["x"],e["z"]-h["z"])<1),None)
        if not fast:
            c(a,"timecmd 5")
        new, t0 = None, time.time()
        while time.time()-t0 < 65 and not new:
            new = new_id()
            if new:
                break
            print("140 progress", round(time.time()-t0), call(a,"bldone "+h["id"]),
                  [call(a,f"get {h['id']} ConstructionWorkCollector {f}") for f in ("WorkAmountDone","WorkAmountRequired","WorkersCount")], flush=True)
            time.sleep(3)
        if not new:
            print("140 new sites", [(e["hid"],e["obj"],round(e["x"],1),round(e["z"],1)) for e in sites(a) if e["hid"] not in before][:8], flush=True)
        if not new:
            raise Blocked("upgrade unavailable, same entity, or no successor within 65s")
        print("140 target", p2(b,"replace target "+new), flush=True)
        state = lambda: p2(b,"replace state")
        point = wait(lambda: (v if (v:=state())["hiddenFrame"]>=0 else None),"old entity never hidden",10)
        check(point["oldExists"] and point["replaceFrame"]>=0,point)
        print("140 new", new, "hidden", point, flush=True)
        done = until(lambda: (v if (v:=state())["hit"]==new and v["clicks"]>0 and v["selected"]==[new] else None),12,.25)
        print("140 done", done, flush=True)
        if not done:
            print("140 last state", state(), flush=True)
            check(False,"successor not hit and selected")
        return dict(old=h["hid"],new=new,hit=done["hit"],selected=done["selected"][0],
                    oldCacheHits=done["oldCacheHits"],replaceFrame=point["replaceFrame"],hiddenFrame=point["hiddenFrame"])
    finally:
        call(a,"timecmd 3")
        if fast:
            call(a,"p2upgrade fast off")
        call(b,"p2replace off")
        for d in (a,b):
            select(d)


def early_skip(a,b):
    menu_pair(a,b)
    c(a,"campmap open 0")
    if not until(lambda: call(b,"campmap state").get("open"),20,.5):
        raise Blocked("guest campaign map unavailable")
    items = c(a,"campaign")["list"].split("~")
    choices = [int(x.split()[0]) for x in items if x.split() and x.split()[0].lstrip("-").isdigit()
               and "ONLYCUTSCENE" not in x and " cutscene " in x]
    if not choices:
        raise Blocked("need mission with skippable start timeline")
    mission = 0 if 0 in choices else choices[0]
    started,calls,ages = [],[],[]
    for age,mid in ((19,mission),(21,mission),(19,mission+1000000)):
        try:
            p2(b,f"skip arm {mission} {mid}")
            state = lambda:p2(b,"skip state")
            wait(lambda: state()["pending"]==str(mid),"skip not queued")
            wait(lambda: state()["age"]>=age-.1,"skip delay",age+3)
            p2(b,"skip start")
            shown = until(lambda: (s if (s:=state())["shown"] else None),18,.15)
            if not shown or shown["shown"]!=1 or not shown["activeOnShow"]:
                raise Blocked("real ShowWithContent did not activate exactly once")
            if not age-.25 <= shown["showAge"] < age+1:
                raise Blocked(f"timeline missed {age}s window: {shown['showAge']:.2f}s")
            time.sleep(.7)
            point = state()
            started.append(point["activeOnShow"])
            calls.append(point["skipCalls"])
            ages.append(round(point["showAge"],2))
        finally:
            call(b,"p2skip finish")
        wait(lambda: not state()["job"] and not state()["playing"],"timeline cleanup",18)
        time.sleep(1)
    return dict(started=started,skipCalls=calls,ages=ages)


# These commands deliberately only observe. A partial measurement cannot pass its row.
OBSERVE = {134:"pfriends fixture",143:"psteam presence"}


def observe_only(row,a,b,detail):
    cmd = OBSERVE[row]
    data = [c(d,cmd) for d in (a,b)]
    why = data[0].get("blocked","no safe stimulus")
    raise Blocked(f"{detail} {why}; {cmd}: {str(data)[:360]}")


PROBES = {119:wall,120:farm,121:priority,125:repeat_cast,126:rays,128:conflict,129:silence,136:steam_failure}
PROBES.update({118:rotation,124:formation_state,130:save_route,132:join_timing,133:click_through,
               135:edit_code,137:endless_end,138:cost_pair,139:packet_life,140:successor,142:early_skip})


def same_nonempty(x, y):
    return bool(x) and x == y


def life(r):
    for tag in ("DeadInProgress","Dead","DeadProcessed","ProjectileFlyData","ProjectileStuckData"):
        if not same_nonempty(r["host"][tag], r["guest"][tag]):
            return False
    return True


# row -> command family, trigger, acceptance predicate over observations
NEEDS = {
    118: ("pbuild", "Q then E, place building and rotated farm", lambda r:
          r["q"] != r["start"] == r["e"] and r["hostAfter"] == r["hostBefore"]
          and r["q"] == r["hostAngle"] == r["guestAngle"] and same_nonempty(r["hostFields"],r["guestFields"])),
    119: ("pbuild", "3 corners, undo, repeat last point after 2s, follow-up click", lambda r:
          r["corners"] == [3,2,0] and r["commits"] == 1 and r["extra"] == 0 and r["preview"] <= 0),  # start may already hold the cursor ghost (parity13: -1); a leak is > 0
    120: ("pbuild", "host farm with fields, guest builds, host resumes", lambda r:
          same_nonempty(r["before"],r["after"]) and r["newFarms"] == 0 and r["guestPlaced"] == 1),
    121: ("pqueue", "promote second construction via guest", lambda r:
          len(r["before"]) >= 2 and r["host"] == r["guest"] == [r["before"][1],r["before"][0]] + r["before"][2:]),
    124: ("pformation", "apply formation, preset, density and factor separately", lambda r:
          all(len(r[k])==4 for k in ("before","expected","host","guest"))
          and r["host"][:2]==r["expected"][:2]
          and abs(r["host"][2]-r["expected"][2])<1e-4 and r["host"][3]==r["expected"][3]
          and all(x != y for x,y in zip(r["before"],r["host"]))),
    125: ("pcast", "select once and cast twice at distinct points", lambda r:
          r["selections"] == 1 and r["activeAfterFirst"] and len(set(map(tuple,r["targets"]))) == 2
          and r["hostHits"] == r["targets"] == r["guestHits"]),
    126: ("pcast", "overlap two rays, stop guest first", lambda r:
          len(set(r["traceIds"])) == 2 and min(r["ticksA"],r["ticksB"]) >= 2
          and r["afterStop"] == [True,False] and r["end"] == [False,False]),
    128: ("pmarks", "equal sequence conflict, suppress first broadcast", lambda r:
          r["seqA"] == r["seqB"] and r["a"] != r["b"] and r["finalA"] == r["finalB"] == r["a"]
          and 2.5 <= r["retrySeconds"] <= 3.8),
    129: ("prwin", "silence guest window reports then disconnect in second round", lambda r:
          len(r["intervals"]) >= 2 and all(1.5 <= t <= 2.5 for t in r["intervals"])
          and 5.5 <= r["silenceRelease"] <= 7 and 0 <= r["disconnectRelease"] < 6 and r["clockDelta"] > 0),
    130: ("psave", "guest auto and manual save while host save held", lambda r:
          r["autoSent"] == 0 and r["guestWrites"] == 0 and r["manualSent"] == [r["name"]]
          and r["uiEnded"] < r["hostReleased"] and r["hostFiles"] == [r["name"]]),
    132: ("psave", "delay clock, hold foreign save, drop session save, stall writer", lambda r:
          r["clock"] >= 1 and r["foreignPending"] == 0 and r["requests"] == 2
          and 18 <= r["retry"] <= 22 and 29 <= r["unstick"] <= 33 and r["saved"]),
    133: ("pmenu", "click covered control before, during, Esc frame+1 and after", lambda r:
          r["eventEnabled"] == [True,False,False,True] and r["clickDelta"] == [1,0,0,1]),
    134: ("pfriends", "empty lists, overflow and delayed host update", lambda r:
          r["emptyAll"] and r["emptyGame"] and r["emptyAll"] != r["emptyGame"]
          and min(r["scrollAll"],r["scrollGame"]) > 0 and 1.5 <= r["refresh"] <= 2.8
          and 0 < r["hosts"] < len(r["order"]) and r["order"] == sorted(r["order"],reverse=True)
          and sum(r["order"]) == r["hosts"]),
    135: ("pedit", "type 124, left, 3, select all, paste 56, backspace, paste button 78", lambda r:
          r["texts"] == ["124","1234","56","5","78"]),
    136: ("psteam", "inject failure callback with known reason and debug string", lambda r:
          str(r["reason"]) in r["log"] and bool(r["debug"]) and r["debug"] in r["log"]),
    137: ("pend", "three counted kills and regular endless end", lambda r:
          r["hostDelta"] == r["guestDelta"] == 3 and r["endCalls"] == [1,1] and r["endlessCalls"] == [1,1]),
    138: ("pcast", "paid then free sandbox guest cast", lambda r:
          r["hits"] == [1,1] and r["paidCost"] > 0 and r["freeCost"] == 0),
    139: ("plife", "record deaths and projectile transitions by wire ID and tick", life),
    140: ("preplace", "upgrade then click successor each frame", lambda r:
          r["old"] != r["new"] and r["hit"] == r["new"] == r["selected"]
          and r["oldCacheHits"] == [0,0,0] and r["hiddenFrame"] - r["replaceFrame"] == 4),
    142: ("pskip", "early skip at 19s, expired at 21s, wrong mission", lambda r:
          r["started"] == [True]*3 and r["skipCalls"] == [1,0,1]),  # menu: foreign id skips too (old rule, ANALYSE-par2a)
    143: ("psteam", "idle, waiting, occupied, disconnected, shutdown", lambda r:
          bool(r["connect"]) and r["presence"] == ["",r["connect"],"",r["connect"],""]),
}


def require_parity(a,b):
    for d,role in ((a,"Host"),(b,"Guest")):
        r = call(d,"psteam presence")
        if not r.get("ok") or r.get("role") != role or "connectSet" not in r:
            raise Blocked(f"{role}: check TestApiExt registration and DINAO_COOP_TESTMODE=1")


def guest_join():
    # Keep B entirely passive: no both_in_game helper, which presses continue on B.
    from pair67 import wait_port
    a, b = wait_port(47811,300), wait_port(47812,300)
    require_parity(a,b)
    wait(lambda: call(a,"saves").get("ok"), "no SavedGames", 180)
    check(not ingame(b), "guest already playing")
    c(a,"load " + SAVE)
    def ready():
        if not ingame(a):
            call(a,"continue")
        return ingame(a) and ingame(b) and ss(a)["guestReady"] and ss(b)["puppetActive"]
    wait(ready, "no automatic guest join", 360)
    t = clock(b)
    wait(lambda: clock(b) > t, "guest clock stopped", 12)
    return a,b


ROWS = set()


def sandbox_prep(a,b):
    # sandbox save for #119/#120/#125-#127: obelisk (prefab 99) and a finished trainer, spawned by the host near the guest camera
    x,z = centre(b)
    c(a,"res 5000")
    print("prep obelisk:", call(a,f"spawn 99 {x+30} {z}"), flush=True)
    r = call(a,"bldsp UnitTrainer 20000")
    roots = [o.split(":")[0] for o in r.get("objs",[]) if o.endswith(":root")]
    print("prep trainer prefabs:", r.get("objs",[])[:8], flush=True)
    if roots:
        print("prep trainer:", call(a,f"spawn {roots[0]} {x-30} {z}"), flush=True)
    time.sleep(8)
    for d,n in ((a,"host"),(b,"guest")):
        print(f"prep {n}: spell {call(d,'spellstate')} trainers {len(ids(d,'UnitTrainer'))}", flush=True)


LIVE = {122:producer,123:disband,127:drag_gates,128:marks,141:workers}


def scenario(row,a,b):
    detail = ""
    if row in LIVE:
        detail = LIVE[row](a,b)
    if row in NEEDS:
        _, action, accept = NEEDS[row]
        if row in OBSERVE:
            observe_only(row,a,b,detail)
        data = PROBES[row](a,b,detail) if row == 128 else PROBES[row](a,b)
        check(accept(data), (action,data))
        detail = str(data)
    return detail


def main():
    arg = sys.argv[2] if len(sys.argv)>2 else "all"
    rows = set(NAMES) if arg in ("","x","all") else set(map(int,arg.split(",")))
    ROWS.update(rows)
    if not rows or rows - NAMES.keys():
        raise SystemExit("select rows 118..143")
    a = b = None
    if 131 in rows:
        try:
            a,b = guest_join()
            res(131,NAMES[131],True,"guest passive, puppet active, clock advancing")
        except Exception as ex:
            res(131,NAMES[131],False,str(ex))
            finish("join failed, remaining rows not run")
    else:
        a,b,joined = start(SAVE)
        if not joined:
            res(0,"join",False)
            finish("remaining rows not run")
        try:
            require_parity(a,b)
        except Blocked as ex:
            res(0,"parity",False,"[BLOCKED] "+str(ex))
            finish("remaining rows not run")
    if SAVE.startswith("sandbox:"):
        sandbox_prep(a,b)
    # Read worker state before disbanding. Drop the link after the other world tests.
    rank = {123:1,129:2,137:3,133:4,142:5}
    for row in sorted(rows-{131}, key=lambda n: (rank.get(n,0),n)):
        try:
            detail = scenario(row,a,b)
        except Blocked as ex:
            res(row,NAMES[row],False,"[BLOCKED] "+str(ex))
        except Exception as ex:
            res(row,NAMES[row],False,f"{type(ex).__name__}: {ex}")
        else:
            res(row,NAMES[row],True,detail)
        if row == 129:  # fixture only, does not change the #129 verdict (ANALYSE-series87 #133)
            try:
                rejoin_settled(a,b)
                print("129 rejoin settled", {k:ss(b).get(k) for k in ("scene","puppetActive","pending")}, flush=True)
            except Exception as ex:
                print("129 rejoin NOT settled:", ex, flush=True)
    finish()


if __name__ == "__main__":
    main()

