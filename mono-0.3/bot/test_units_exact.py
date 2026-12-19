"""Units must match: same count per category and unit type, same positions, host vs guest (puppet mode).

Phases: (1) live; (2) combat: guest sends its soldiers against the nearest enemy, host at speed 4, until the
enemy or citizen count changes (deaths); (3) pause: positions identical (<= 0.01 m), counts equal.
Live tolerance = 0.5 m + 12 m/s * |session time between the two queries| (queries are not at the same instant).
A = host (-coop host), B = guest (-coop guest), both on the main menu. Output is kept short on purpose."""
import math
import sys
import threading
import time
from collections import defaultdict

from common import boot, parse_units

SAVE = sys.argv[1] if len(sys.argv) > 1 else "test 1"
COMBAT_MIN = float(sys.argv[2]) if len(sys.argv) > 2 else 5
SHOTS = "D:/coop-test/dinao/logs/shots"
W, H = 1280, 720
drivers = {}
ts = [threading.Thread(target=lambda n, p: drivers.__setitem__(n, boot(p, SAVE)), args=x) for x in (("A", 47811), ("B", 47812))]
for t in ts:
    t.start()
for t in ts:
    t.join()
a, b = drivers["A"], drivers["B"]
time.sleep(3)


def census_both():
    res = {}
    th = [threading.Thread(target=lambda n, d: res.__setitem__(n, d.cmd("census")), args=x) for x in (("A", a), ("B", b))]
    for t in th:
        t.start()
    for t in th:
        t.join()
    return res["A"], res["B"]


def parse(c):
    groups = defaultdict(list)
    for item in c.get("list", "").split(";"):
        if item.strip():
            parts = item.split()
            cat, obj, x, z = parts[:4]
            hp = float(parts[6]) if len(parts) > 6 else -1.0
            groups[(cat, int(obj))].append((float(x), float(z), hp))
    return groups


def counts_without_projectiles(c):
    return " ".join(kv for kv in c.get("counts", "").split() if not kv.startswith("projectile"))


def projectile_counts(c):
    return " ".join(kv for kv in c.get("counts", "").split() if kv.startswith("projectile"))


stats = defaultdict(lambda: {"n": 0, "bad": 0, "max": 0.0, "examples": []})


def compare(phase, exact=False):
    ca, cb = census_both()
    skew = abs(ca.get("session", 0) - cb.get("session", 0))
    tol = 0.01 if exact else 0.5 + 12 * skew
    ga, gb = parse(ca), parse(cb)
    problems, worst, worst_hp = [], 0.0, 0.0
    if counts_without_projectiles(ca) != counts_without_projectiles(cb):
        problems.append(f"counts host {counts_without_projectiles(ca)} guest {counts_without_projectiles(cb)}")
    # arrows live a fraction of a second: their counts must only match when paused
    if exact and projectile_counts(ca) != projectile_counts(cb):
        problems.append(f"projectiles host {projectile_counts(ca)} guest {projectile_counts(cb)}")
    for key in set(ga) | set(gb):
        pa, pb = ga.get(key, []), gb.get(key, [])
        pairs = sorted((math.hypot(p[0] - q[0], p[1] - q[1]), i, j) for i, p in enumerate(pa) for j, q in enumerate(pb))
        ua, ub = set(), set()
        for dist, i, j in pairs:
            if i in ua or j in ub:
                continue
            ua.add(i)
            ub.add(j)
            worst = max(worst, dist)
            if dist > tol:
                problems.append(f"{key} {dist:.2f} m (tol {tol:.2f})")
            hpa, hpb = pa[i][2], pb[j][2]
            if hpa >= 0 or hpb >= 0:
                worst_hp = max(worst_hp, abs(hpa - hpb))
                if exact and abs(hpa - hpb) > 0.01:  # live: a hit can land between the two queries, only reported
                    problems.append(f"{key} health host {hpa:.1f} guest {hpb:.1f}")
    s = stats[phase]
    s["n"] += 1
    s["max"] = max(s["max"], worst)
    s["hp"] = max(s.get("hp", 0.0), worst_hp)
    s["proj"] = f"host {projectile_counts(ca)} | guest {projectile_counts(cb)}"
    if problems:
        s["bad"] += 1
        s["examples"] += problems[:2]
    return ca


def summary(phase):
    s = stats[phase]
    print(f"{phase}: {s['n']} checks, {s['bad']} with problems, max position difference {s['max']:.3f} m, "
          f"max health difference {s.get('hp', 0):.1f}; last projectiles {s.get('proj')}")
    for e in s["examples"][:4]:
        print("   ", e)


def totals(c):
    out = defaultdict(int)
    for kv in c.get("counts", "").split():
        k, v = kv.split("=")
        out[k.split("(")[0]] += int(v)
    return dict(out)


# phase 1: live
for _ in range(3):
    time.sleep(3)
    first = compare("live")
summary("live")
print("start counts:", totals(first))

# phase 2: combat
soldiers = [u for u in parse_units(b.cmd("units 1000")) if 40 < u[4] < W - 40 and 100 < u[5] < H - 100]
xs, ys = [u[4] for u in soldiers], [u[5] for u in soldiers]
b.drag(0, max(5, min(xs) - 25), max(5, min(ys) - 25), min(W - 5, max(xs) + 25), min(H - 5, max(ys) + 25))
time.sleep(0.7)
cx = sum(u[2] for u in soldiers) / len(soldiers)
cz = sum(u[3] for u in soldiers) / len(soldiers)
enemies = [tuple(map(float, it.split()[2:4])) for it in b.cmd("census")["list"].split(";") if it.startswith("enemy ") and it.split()[4] == "1"]
ex, ez = min(enemies, key=lambda p: math.hypot(p[0] - cx, p[1] - cz))
print(f"guest selected {b.cmd('status').get('selected')}, nearest enemy at {ex:.0f},{ez:.0f} ({math.hypot(ex - cx, ez - cz):.0f} m)")
# attack-move: right-click the ground next to the enemy (the enemy itself may be off screen)
sp = b.cmd(f"toscreen {ex} 0 {ez}")
tx, ty = min(max(sp["x"], 20), W - 20), min(max(sp["y"], 20), H - 20)
b.click(1, tx, ty)
b.cmd("virtual off")
a.cmd("timecmd 4")
start = totals(first)
end = time.time() + COMBAT_MIN * 60
changed_at = None
paused_in_combat = False
while time.time() < end:
    time.sleep(1)
    c = compare("combat")
    now = totals(c)
    # deaths: fewer enemies, or fewer citizens than the most seen so far (births alone do not count)
    peak_citizens = max(peak_citizens, now.get("citizen", 0)) if "peak_citizens" in globals() else now.get("citizen", 0)
    died = now.get("enemy", 0) < start.get("enemy", 0) or now.get("citizen", 0) < peak_citizens
    if died and changed_at is None:
        changed_at = time.time()
        print("deaths:", start, "->", now)
    proj = sum(v for k, v in now.items() if k.startswith("projectile"))
    if (proj > 0 or now.get("dead", 0) > 0) and not paused_in_combat:
        a.cmd("timecmd 2")
        time.sleep(2.5)
        print(f"paused in combat: host projectiles {proj}, dead {now.get('dead', 0)}")
        for _ in range(2):
            compare("paused in combat", exact=True)
            time.sleep(1)
        summary("paused in combat")
        paused_in_combat = True
        a.cmd("timecmd 4")
    if changed_at and paused_in_combat and time.time() - changed_at > 30:
        break
summary("combat")
print("end counts:", totals(c))
a.cmd(f"shot {SHOTS}/exact-host-combat.png")
b.cmd(f"shot {SHOTS}/exact-guest-combat.png")

# phase 3: pause
a.cmd("timecmd 2")
time.sleep(2.5)
print("timeScale host", a.cmd("status").get("timeScale"), "guest", b.cmd("status").get("timeScale"))
for _ in range(3):
    compare("paused", exact=True)
    time.sleep(1)
summary("paused")
a.cmd("timecmd 3")

ok = all(s["bad"] == 0 for s in stats.values())
print(("PASS" if ok else "FAIL") + ("" if changed_at else " (no deaths happened during combat)"))
sys.exit(0 if ok else 1)
