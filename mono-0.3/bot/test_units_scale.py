"""Scale + accuracy test. Host clones N live enemies, runs at speed 4.
Live checks compare the guest's units with the host's units at EXACTLY the guest's session time (host keeps a short
position history and interpolates between its two frames around that time), so query timing does not count.
Paused checks compare both censuses directly (must be identical). Matching per category + unit type by nearest
position (grid search). Prints only summaries.
Usage: test_units_scale.py [N=2000] [seconds=60]. A = host (-coop host), B = guest (-coop guest), on the main menu."""
import math
import sys
import threading
import time
from collections import defaultdict

from common import boot, guest_log

N = int(sys.argv[1]) if len(sys.argv) > 1 else 2000
SECONDS = float(sys.argv[2]) if len(sys.argv) > 2 else 60
drivers = {}
ts = [threading.Thread(target=lambda n, p: drivers.__setitem__(n, boot(p, "test 1")), args=x) for x in (("A", 47811), ("B", 47812))]
for t in ts:
    t.start()
for t in ts:
    t.join()
a, b = drivers["A"], drivers["B"]
time.sleep(3)


def both(cmd):
    res = {}
    th = [threading.Thread(target=lambda n, d: res.__setitem__(n, d.cmd(cmd)), args=x) for x in (("A", a), ("B", b))]
    for t in th:
        t.start()
    for t in th:
        t.join()
    return res["A"], res["B"]


def groups(c):
    g = defaultdict(list)
    for item in c.get("list", "").split(";"):
        p = item.split()
        if len(p) >= 4:
            g[(p[0], int(p[1]))].append((float(p[2]), float(p[3]), float(p[6]) if len(p) > 6 else -1.0))
    return g


def match(pa, pb, radius=6.0):
    grid = defaultdict(list)
    for j, (x, z, _) in enumerate(pb):
        grid[(int(x // 2), int(z // 2))].append(j)
    cand = []
    r = int(math.ceil(radius / 2))
    for i, (x, z, _) in enumerate(pa):
        cx, cz = int(x // 2), int(z // 2)
        for dx in range(-r, r + 1):
            for dz in range(-r, r + 1):
                for j in grid.get((cx + dx, cz + dz), ()):
                    d = math.hypot(x - pb[j][0], z - pb[j][1])
                    if d <= radius:
                        cand.append((d, i, j))
    cand.sort()
    ua, ub, out = set(), set(), []
    for d, i, j in cand:
        if i in ua or j in ub:
            continue
        ua.add(i)
        ub.add(j)
        out.append((d, abs(pa[i][2] - pb[j][2])))
    return out, len(pa) - len(ua)


results = defaultdict(list)


def check(label, exact=False):
    if exact:
        ca, cb = both("census")
        gap = 0.0
    else:
        a.cmd("history on")
        time.sleep(0.8)
        cb = b.cmd("census")
        ca = a.cmd(f"censusat {cb['session']}")
        a.cmd("history off")
        if not ca.get("ok"):
            print(f"[{label}] no host history at guest time: {ca.get('error')}")
            return False
        gap = ca.get("frameGap", 0)
    ga, gb = groups(ca), groups(cb)
    dists, hps, unmatched, count_diff = [], [], 0, 0
    for key in set(ga) | set(gb):
        m, um = match(ga.get(key, []), gb.get(key, []))
        dists += [d for d, _ in m]
        hps += [h for _, h in m]
        unmatched += um
        count_diff += abs(len(ga.get(key, [])) - len(gb.get(key, [])))
    na, nb = sum(len(v) for v in ga.values()), sum(len(v) for v in gb.values())
    dists.sort()
    p99 = dists[int(len(dists) * 0.99)] if dists else 0
    mx = dists[-1] if dists else 0
    fa, fb = both("status")
    proj_ok = True
    if exact:
        pa = [kv for kv in ca["counts"].split() if kv.startswith("projectile")]
        pb = [kv for kv in cb["counts"].split() if kv.startswith("projectile")]
        proj_ok = pa == pb
    ok = count_diff == 0 and unmatched == 0 and mx <= (0.01 if exact else 0.10) and proj_ok and \
        (not exact or (max(hps) if hps else 0) <= 0.01)
    results[label].append((ok, mx, p99))
    print(f"[{label}] n {na}/{nb} countdiff {count_diff} unmatched {unmatched} | mean {sum(dists) / max(1, len(dists)):.4f} "
          f"p99 {p99:.4f} max {mx:.4f} m | host frame gap {gap:.3f}s | fps {fa.get('fps')}/{fb.get('fps')}{'' if ok else '  <-- FAIL'}")
    return ok


ok = check("start")
src = next(it.split()[5] for it in a.cmd("census")["list"].split(";") if it.startswith("enemy ") and it.split()[4] == "1")
print(f"host clones live enemy {src} x {N}:", a.cmd(f"clonemany {src} {N} 1.5").get("ok"))
a.cmd("timecmd 4")
time.sleep(3)
end = time.time() + SECONDS
while time.time() < end:
    ok &= check("live")
    time.sleep(1)
a.cmd("timecmd 2")
time.sleep(2.5)
for i in range(2):
    ok &= check("paused", exact=True)
    time.sleep(1)
a.cmd("timecmd 3")
for side, path in (("host", "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"), ("guest", guest_log())):
    lines = [l for l in open(path, encoding="utf-8", errors="replace") if "host snapshot:" in l or "guest puppets:" in l]
    print(side, "perf:", lines[-2].strip()[19:] if len(lines) > 1 else "none")
for label, rs in results.items():
    print(f"{label}: {sum(1 for r in rs if r[0])}/{len(rs)} checks ok, worst max {max(r[1] for r in rs):.4f} m, worst p99 {max(r[2] for r in rs):.4f} m")
print("PASS" if ok else "FAIL")
sys.exit(0 if ok else 1)
