"""0.4.1 boss health bar check (orchestrator point 1). Starts campaign mission M from the main menu, brings the boss
(max-HP enemy) to the player's town hall so the mission script sees it (old Mono code: Mission5AllUpdate shows the bar
when the boss is Detected, visible and has an attack target), then watches the game's BossHp bar.
Solo ("-coop solo", copy A only, no co-op session): does the GAME show a bar in this mission at all?
Pair (host A + guest B): the bar must be on both with the same values, also after damage.
Usage: bossbar67.py <ignored> "<mission id>[:pair]"   (negative ids as id-123). Test copies only."""
import sys
import time

from drv import wait_port
from pair67 import call, st

ARG = (sys.argv[2] if len(sys.argv) > 2 else "").split(":")
M = int(ARG[0].replace("id", ""))
PAIR = "pair" in ARG
results = []


def res(name, ok, info=""):
    results.append((name, ok, info))
    print(f"[{name}] {'PASS' if ok is True else 'FAIL' if ok is False else 'INFO'} {info}", flush=True)


def finish():
    print(f"==== {sum(1 for r in results if r[1] is True)} pass / {sum(1 for r in results if r[1] is False)} fail")
    for n, ok, info in results:
        print(f"  {'PASS' if ok is True else 'FAIL' if ok is False else 'INFO'} {n}: {str(info)[:300]}")
    sys.exit(0)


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


def shown(d):
    r = call(d, "boss")
    return [x for x in r.get("bars", []) if x.get("shown")], r


def enemies(d):
    c = call(d, "census")
    out = [x.split() for x in c.get("list", "").split(";") if x.startswith("enemy ")]
    return [p for p in out if len(p) >= 7]


def townhall(d):
    for t in ("Components.TownHall", "Components.TownHallAlternative"):
        ids = (call(d, f"find {t} 5").get("ids") or "").split()
        for e in ids:
            p = call(d, f"pos {e}")
            if p.get("ok"):
                return p["x"], p["z"], t
    return None


t0 = time.time()
a = wait_port(47811, 300)
b = wait_port(47812, 300) if PAIR else None
both = (a, b) if PAIR else (a,)
ok = until(lambda: all(st(d).get("scene") == "MainMenu" and call(d, "saves").get("ok") for d in both), 240)
print(f"menus after {time.time() - t0:.0f} s: " + " ".join(str(st(d)) for d in both))
if not ok:
    res("main menu", False)
    finish()
time.sleep(8)
print("host campmap open:", call(a, "campmap open 0"))
camp = call(a, "campaign").get("list", "").split("~")
print("mission:", next((x for x in camp if x.split() and x.split()[0] == str(M)), ""))
print(f"mapstart {M}:", call(a, f"mapstart {M}"))
hw = until(lambda: (st(a).get("scene") == "GameWorld" and not st(a).get("loading")) or (call(a, "continue").get("ok") and False), 300)
res("host in the mission", bool(hw), f"{st(a)}")
if not hw:
    finish()
time.sleep(3)
for _ in range(3):
    if playing(a):
        call(a, "cutscene skip")
        until(lambda: playing(a) is False, 20, 1)
    call(a, "continue")
    time.sleep(2)
if PAIR:
    gs = None
    for i in range(80):
        if i % 10 == 0:
            call(a, "continue")
            if playing(a):
                call(a, "cutscene skip")
            # a new mission starts with its clock stopped; the host saves for the guest only once it runs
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
time.sleep(10)
for d in both:
    print("bars before:", call(d, "boss"))

th = townhall(a)
print("town hall:", th)
en = sorted(enemies(a), key=lambda p: -float(p[6]))
print("top enemies (obj x z ? ent hp):", [" ".join(p[:7]) for p in en[:5]])
if not en or not th:
    res("boss candidate and town hall found", False, f"enemies {len(en)} town hall {th}")
    finish()
for p in en[:3]:
    fog = call(a, f"get {p[5]} Components.RawComponents.HideUnitInFog Value")
    print(f"candidate {p[5]} obj {p[1]} hp {p[6]}: hideInFog {fog.get('value')} comps {call(a, f'comps {p[5]}').get('comps', '')[:400]}")

got = None
for k, boss in enumerate(en[:3]):
    x, z = th[0] + 22, th[1] + 22
    print(f"candidate {k}: teleport {boss[5]} to {x:.0f} {z:.0f}:", call(a, f"teleport {boss[5]} {x} {z}"))
    t1 = time.time()
    while time.time() - t1 < 60:
        sa, ra = shown(a)
        if sa:
            got = (boss, sa[0], time.time() - t1)
            break
        time.sleep(2)
    print(f"  host boss bars after {time.time() - t1:.0f} s: {ra}")
    if got:
        break
    if PAIR:
        print("  guest:", call(b, "boss"))

if not PAIR:
    # single player: what does the game itself do?
    res(f"game shows a boss bar in mission {M} (single player)", None,
        f"YES: {got[1]} after {got[2]:.0f} s, candidate {got[0][5]} obj {got[0][1]}" if got else f"NO bar (3 candidates at the town hall, 60 s each); calls {call(a, 'boss').get('calls')}")
    if got:
        boss = got[0]
        print("half HP:", call(a, f"set {boss[5]} Components.Health currentHealth {float(boss[6]) / 2}"))
        time.sleep(4)
        sa, ra = shown(a)
        res("bar follows damage (single player)", None, f"{ra}")
    finish()

# pair: both must show the same bar
if not got:
    sb, rb = shown(b)
    res("boss bar on the host after bringing the boss to the town", False, f"host {call(a, 'boss')} guest {rb}")
    finish()
boss = got[0]
sb = until(lambda: shown(b)[0], 15, 1)
sa, ra = shown(a)
sb, rb = shown(b)
res("boss bar on the host", bool(sa), f"{sa}")
res("boss bar on the guest", bool(sb), f"{sb}")


def same(x, y):
    if not x or not y:
        return False
    hx, hy = x[0], y[0]
    mx = float(hx.get("max") or 1)
    return hx.get("name") == hy.get("name") and hx.get("max") == hy.get("max") and abs(float(hx.get("value") or 0) - float(hy.get("value") or 0)) <= max(1.0, 0.02 * mx)


res("boss bar same name/max/value", same(sa, sb), f"host {sa} guest {sb}")
print("half HP:", call(a, f"set {boss[5]} Components.Health currentHealth {float(boss[6]) / 2}"))
time.sleep(5)
sa, ra = shown(a)
sb, rb = shown(b)
res("boss bar same after damage", same(sa, sb) and float(sa[0].get("value") or 0) < float(sa[0].get("max") or 0) * 0.75,
    f"host {sa} guest {sb}")
print("kill:", call(a, f"set {boss[5]} Components.Health currentHealth 0"))
time.sleep(8)
print("bars after kill host", call(a, "boss"), "guest", call(b, "boss"))
alive = all(st(d).get("scene") == "GameWorld" for d in both)
res("both still in the game after the kill", alive, " ".join(str(st(d)) for d in both))
finish()
