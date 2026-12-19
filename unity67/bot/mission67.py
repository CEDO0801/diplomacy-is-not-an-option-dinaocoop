"""0.4.0 campaign mission acceptance (undead branch, boss missions): both copies start in the main menu.
Host opens the campaign map, starts mission M (mapstart), skips a start cutscene (host skip ends both), the guest
joins the mission. Then SECS seconds of stability: live unit checks every 20 s (guest census against the host's
history; the undead faction counts as its own categories 'undead' / 'zombie', not as citizens), paused exact checks
with economy at the middle and the end. Stage 'boss': the boss health bar (BossHp) on both with the same values, the
host kills the boss (max-HP enemy) -> it is gone on the guest, then the win screen on both.
Stage 'missionN' (e.g. mission5 in King 5 UndeadBoss): the branch panel with that mission's data opens on both, the guest's
"other branch" is blocked, the host's goes to the other branch -> both copies end up in the same new mission (5c), the
guest joins it, units equal.
Test copies only. Arg 2: "<mission id>[:boss][:missionN][:<secs>]"."""
import sys
import time

import sync_check
from drv import wait_port
from pair67 import call, economy, st

ARG = (sys.argv[2] if len(sys.argv) > 2 else "").split(":")
M = int(ARG[0].replace("id", ""))  # "id-123": a leading minus would look like a PowerShell parameter
BOSS = "boss" in ARG
BRANCH = next((x for x in ARG[1:] if x.startswith("mission")), None)  # e.g. mission5 = Ozzie choice into the undead branch
SECS = next((int(x) for x in ARG[1:] if x.isdigit()), 120)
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


def alive():
    sa, sb = st(a), st(b)
    return not sa.get("dead") and not sb.get("dead") and sa.get("scene") == "GameWorld" and sb.get("scene") == "GameWorld", sa, sb


def finish():
    print(f"==== {sum(1 for r in results if r[1] is True)} pass / {sum(1 for r in results if r[1] is False)} fail")
    for n, ok, info in results:
        print(f"  {'PASS' if ok is True else 'FAIL' if ok is False else 'INFO'} {n}: {str(info)[:300]}")
    sys.exit(0)


t0 = time.time()
a = wait_port(47811, 300)
b = wait_port(47812, 300)
ok = until(lambda: st(a).get("scene") == "MainMenu" and st(b).get("scene") == "MainMenu" and call(a, "saves").get("ok") and call(b, "saves").get("ok"), 240)
print(f"menus after {time.time() - t0:.0f} s: A {st(a)} B {st(b)}")
if not ok:
    res("both in the main menu", False)
    finish()
time.sleep(8)
print("dlc host:", call(a, "dlc"))
print("dlc guest:", call(b, "dlc"))
print("host campmap open:", call(a, "campmap open 0"))
until(lambda: call(b, "campmap state").get("open") is True, 15, 1)
camp = call(a, "campaign").get("list", "").split("~")
line = next((x for x in camp if x.split() and x.split()[0] == str(M)), "")
print("mission:", line)
print(f"mapstart {M}:", call(a, f"mapstart {M}"))
hw = until(lambda: (st(a).get("scene") == "GameWorld" and not st(a).get("loading")) or (call(a, "continue").get("ok") and False), 300)
res("host in the mission", bool(hw), f"{st(a)}")
if not hw:
    finish()
time.sleep(3)
if playing(a):
    gp = until(lambda: playing(b), 60, 1)
    res("start cutscene on the guest too", gp is True)
    time.sleep(2)
    call(a, "cutscene skip")
    until(lambda: playing(a) is False, 20, 1)
    until(lambda: playing(b) is False, 20, 1)

gs = None
for i in range(80):
    if i % 10 == 0:
        call(a, "continue")
        if playing(a):
            call(a, "cutscene skip")
        if (call(a, "sessiontime").get("t") or 0) < 1:
            call(a, "timecmd 3")
    gs = st(b)
    if gs.get("scene") == "GameWorld" and not gs.get("loading") and (gs.get("timeScale") or 0) > 0:
        break
    call(b, "continue")
    time.sleep(3)
res("guest in the mission", (gs or {}).get("scene") == "GameWorld", f"{gs}")
if (gs or {}).get("scene") != "GameWorld":
    finish()
call(a, "timecmd 3")
time.sleep(8)
call(a, "frames"); call(b, "frames")


def paused_check(label):
    print("  pause:", call(a, "timecmd 2"))
    time.sleep(3)
    try:
        okc, ln, ca = sync_check.check(a, b, label, exact=True)
    except Exception as e:  # noqa: BLE001
        okc, ln, ca = False, f"[{label}] error {type(e).__name__}: {e}", {}
    print(ln)
    cb = call(b, "census")
    print(f"  counts host  {ca.get('counts')}\n  counts guest {cb.get('counts')}")
    res(f"{label}: units equal (categories incl. undead)", okc, ln.splitlines()[0])
    cat = lambda c: {k: v for k, v in sync_check.counts(c).items() if not k.startswith("projectile")}
    res(f"{label}: category counts equal", cat(ca) == cat(cb), f"host {cat(ca)} guest {cat(cb)}")
    ea, _ = economy(a)
    eb, _ = economy(b)
    diff = {k: (ea.get(k), eb.get(k)) for k in sorted(set(ea) | set(eb)) if ea.get(k) != eb.get(k)}
    res(f"{label}: economy equal", not diff, f"{diff}" if diff else f"{len(ea)} types")
    print("  resume:", call(a, "timecmd 3"))
    time.sleep(2)
    return ca


# big maps (5000+ units): the guest's positions converge a few seconds after the join; measure how long (max 30 s)
t_conv = time.time()
for _ in range(10):
    try:
        okv, lnv, _ = sync_check.check(a, b, "converge", exact=False, live_max=1.5)
    except Exception as e:  # noqa: BLE001
        okv, lnv = False, f"error {e}"
    if okv:
        break
    time.sleep(3)
res("positions converged after the join", okv, f"{time.time() - t_conv:.0f} s; {lnv.splitlines()[0]}")
paused_check("start")
end, n, live_fail = time.time() + SECS, 0, []
mid_done = False
while time.time() < end:
    time.sleep(20)
    n += 1
    up, sa, sb = alive()
    if not up:
        res(f"stable {SECS} s", False, f"copy down after {n * 20} s: A {sa} B {sb}")
        finish()
    try:
        okc, ln, _ = sync_check.check(a, b, f"live {n}", exact=False, live_max=0.10)
    except Exception as e:  # noqa: BLE001
        okc, ln = False, f"[live {n}] error {type(e).__name__}: {e}"
    print(ln)
    if not okc:
        live_fail.append(ln.splitlines()[0])
    if not mid_done and time.time() > end - SECS / 2:
        paused_check("middle")
        mid_done = True
res(f"stable {SECS} s (both in the game)", alive()[0])
res("live unit checks", not live_fail, "; ".join(live_fail[:4]) or f"{n} checks")
host_end = paused_check("end")

if BOSS:
    sh = lambda r: [x for x in r.get("bars", []) if x.get("shown")]
    print("boss bars before (no fight yet) host", call(a, "boss"), "guest", call(b, "boss"))

    def enemies(d, c=None):
        c = c or call(d, "census")
        out = [x.split() for x in c.get("list", "").split(";") if x.startswith("enemy ")]
        return [p for p in out if len(p) >= 7]

    def twin(p, lst):
        # the guest's copy of host unit p: same object, nearest position
        cand = [q for q in lst if q[1] == p[1]]
        if not cand:
            return None
        q = min(cand, key=lambda q: (float(q[2]) - float(p[2])) ** 2 + (float(q[3]) - float(p[3])) ** 2)
        return q if abs(float(q[2]) - float(p[2])) < 15 and abs(float(q[3]) - float(p[3])) < 15 else None

    def pair(p):
        # host unit p now (by entity) and its guest twin near the host's current spot (bosses walk)
        ha, hb = enemies(a), enemies(b)
        cur = next((q for q in ha if q[5] == p[5]), None)
        if cur is None:
            return None, None
        tw = twin(cur, hb)
        if tw is None:
            cand = [q for q in hb if q[1] == cur[1]]
            tw = min(cand, key=lambda q: (float(q[2]) - float(cur[2])) ** 2 + (float(q[3]) - float(cur[3])) ** 2) if cand else None
        return cur, tw

    en = sorted(enemies(a, host_end), key=lambda p: -float(p[6]))
    if not en:
        res("boss: enemy found on the host", False, "no enemies")
        finish()
    won, killed = False, []
    for k, boss in enumerate(en[:5]):
        cur0, tw = pair(boss)
        print(f"boss candidate {k}: host {cur0} guest {tw}")
        if k == 0:
            res("boss: on both with the same HP", cur0 is not None and tw is not None and abs(float(tw[6]) - float(cur0[6])) <= max(0.5, 0.01 * float(cur0[6])),
                f"host {cur0[6] if cur0 else None} guest {tw[6] if tw else None}")
            half = float(boss[6]) / 2
            print("half HP:", call(a, f"set {boss[5]} Components.Health currentHealth {half}"))
            time.sleep(6)
            ba, bb = call(a, "boss"), call(b, "boss")
            # the boss moves and may regenerate: read both sides back to back, find the host boss by its entity,
            # the guest twin near the host boss's current spot, and compare host vs guest (not vs the set value)
            cur, tw2 = pair(boss)
            hh = float(cur[6]) if cur else None
            gh = float(tw2[6]) if tw2 else None
            ok = hh is not None and gh is not None and gh < float(boss[6]) * 0.75 and abs(gh - hh) <= max(1.0, 0.01 * float(boss[6]))
            res("boss: damage arrives on the guest (host vs guest HP)", ok, f"host {hh} guest {gh} set {half} max {boss[6]} host pos {cur[2:4] if cur else None} guest pos {tw2[2:4] if tw2 else None}")
            print("boss bars after damage host", ba, "guest", bb)
            if sh(ba) or sh(bb):
                res("boss: health bar on both", bool(sh(ba)) and bool(sh(bb)), f"host {ba} guest {bb}")
                if sh(ba) and sh(bb):
                    h, g = sh(ba)[0], sh(bb)[0]
                    res("boss: health bar values equal", (h.get("value"), h.get("hp")) == (g.get("value"), g.get("hp")), f"host {h} guest {g}")
            else:
                res("boss: health bar (not shown by the game on either side)", None, f"host {ba} guest {bb}")
        print("kill:", call(a, f"set {boss[5]} Components.Health currentHealth 0"))
        killed.append(boss)
        time.sleep(10)
        # the guest twin found before the kill, by its guest entity
        tw3 = next((q for q in enemies(b) if tw and q[5] == tw[5]), None) if tw else twin(boss, enemies(b))
        res(f"boss: kill {k} arrives on the guest", tw3 is None or float(tw3[6]) <= 0, f"guest {tw3} (twin before {tw})")
        if until(lambda: call(a, "winlose").get("open"), 45 if k == 0 else 25, 3):
            won = True
            break
        print(f"  no win after kill {k}: next candidate")
    if won:
        res("boss: win screen on the host", won, f"{call(a, 'winlose')} after {len(killed)} kills")
    else:
        # the mission's own win needs more than the kill (6a: caravan/labyrinth): end it the game's way on the host
        # and check the win reaches the guest; the real win condition stays "not checked"
        res("boss: win by killing (mission needs more than the kill)", None, f"no win after {len(killed)} kills")
        print("endmission win host:", call(a, "endmission win"))
        won = bool(until(lambda: call(a, "winlose").get("open"), 30, 2))
        res("boss: win screen on the host (endmission win)", won, f"{call(a, 'winlose')}")
    if won:
        wb = until(lambda: call(b, "winlose").get("open"), 30, 2)
        res("boss: win screen on the guest", bool(wb), f"{call(b, 'winlose')}")
    print("boss bars end host", call(a, "boss"), "guest", call(b, "boss"))

if BRANCH:
    print("branch host show:", call(a, f"branchpanel show {BRANCH}"))
    print("branch guest show:", call(b, f"branchpanel show {BRANCH}"))
    pa, pb = call(a, "branchpanel state"), call(b, "branchpanel state")
    res("branch: panel open on both", pa.get("open") is True and pb.get("open") is True, f"host {pa} guest {pb}")
    target = (pa.get("link") or ">").split(">")[-1]
    print("branch target mission:", target, "host mission", call(a, "missionid"))
    gb = call(b, "branchpanel other")
    time.sleep(3)
    res("branch: guest 'other branch' blocked (guest still in its mission)", call(b, "missionid").get("id") == str(M), f"{gb} {call(b, 'missionid')}")
    print("host other:", call(a, "branchpanel other"))
    ha = until(lambda: call(a, "missionid").get("id") == target and st(a).get("scene") == "GameWorld" and not st(a).get("loading") or (call(a, "continue").get("ok") and False), 300)
    res("branch: host in the other-branch mission", bool(ha), f"{call(a, 'missionid')} {st(a)}")
    gs = None
    for i in range(80):
        if i % 10 == 0:
            call(a, "continue")
            if playing(a):
                call(a, "cutscene skip")
            if (call(a, "sessiontime").get("t") or 0) < 1:
                call(a, "timecmd 3")
        gs = st(b)
        if call(b, "missionid").get("id") == target and gs.get("scene") == "GameWorld" and not gs.get("loading") and (gs.get("timeScale") or 0) > 0:
            break
        call(b, "continue")
        time.sleep(3)
    res("branch: guest follows into the same mission", call(b, "missionid").get("id") == target, f"host {call(a, 'missionid')} guest {call(b, 'missionid')} {gs}")
    call(a, "timecmd 3")
    time.sleep(10)
    paused_check("after branch")
finish()
