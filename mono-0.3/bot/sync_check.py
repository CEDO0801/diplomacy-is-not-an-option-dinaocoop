"""Shared unit sync checks (same method as test_units_scale): live = guest census vs host history at the guest's
session time; paused = both censuses directly. Matching per category + unit type by nearest position."""
import math
import threading
import time
from collections import defaultdict


def both(a, b, cmd):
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
            br = (float(p[7]), float(p[8]), float(p[9]), float(p[10])) if len(p) > 10 else None
            g[(p[0], int(p[1]))].append((float(p[2]), float(p[3]), float(p[6]) if len(p) > 6 else -1.0, br, p[5] if len(p) > 5 else ""))
    return g


def match(pa, pb, radius=6.0):
    grid = defaultdict(list)
    for j, (x, z, *_) in enumerate(pb):
        grid[(int(x // 2), int(z // 2))].append(j)
    cand = []
    r = int(math.ceil(radius / 2))
    for i, (x, z, *_) in enumerate(pa):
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
        br = pa[i][3]
        jump = False
        if br is not None and d > 0.02:
            # the guest shows a real host state one frame off: not a position error (counted as "frame-offset")
            dr = min(math.hypot(br[0] - pb[j][0], br[1] - pb[j][1]), math.hypot(br[2] - pb[j][0], br[3] - pb[j][1]))
            if dr < d:
                d, jump = dr, True
        out.append((d, abs(pa[i][2] - pb[j][2]), jump, (pa[i], pb[j])))
    return out, len(pa) - len(ua)


def counts(c):
    return dict(kv.split("=", 1) for kv in c.get("counts", "").split() if "=" in kv)


def check(a, b, label, exact=False, live_max=0.10):
    """Returns (ok, line, host census)."""
    if exact:
        ca, cb = both(a, b, "census")
    else:
        a.cmd("history on")
        time.sleep(0.8)
        cb = b.cmd("census")
        ca = a.cmd(f"censusat {cb.get('session')}")
        a.cmd("history off")
        if not ca.get("ok"):
            return False, f"[{label}] no host history at guest time: {ca.get('error')}", ca
    ga, gb = groups(ca), groups(cb)
    dists, hps, unmatched, count_diff, jumps, worst = [], [], 0, 0, 0, []
    for key in set(ga) | set(gb):
        m, um = match(ga.get(key, []), gb.get(key, []))
        dists += [d for d, *_ in m]
        hps += [h for _, h, *_ in m]
        jumps += sum(1 for _, _, j, _ in m if j)
        worst += [(d, key, pr) for d, _, _, pr in m if d > live_max]
        unmatched += um
        count_diff += abs(len(ga.get(key, [])) - len(gb.get(key, [])))
    na, nb = sum(len(v) for v in ga.values()), sum(len(v) for v in gb.values())
    dists.sort()
    p99 = dists[int(len(dists) * 0.99)] if dists else 0
    mx = dists[-1] if dists else 0
    proj_ok = True
    if exact:
        pa = [kv for kv in ca["counts"].split() if kv.startswith("projectile")]
        pb = [kv for kv in cb["counts"].split() if kv.startswith("projectile")]
        proj_ok = pa == pb
    ok = count_diff == 0 and unmatched == 0 and mx <= (0.01 if exact else live_max) and proj_ok and \
        (not exact or (max(hps) if hps else 0) <= 0.01)
    line = (f"[{label}] n {na}/{nb} countdiff {count_diff} unmatched {unmatched} | mean {sum(dists) / max(1, len(dists)):.4f} "
            f"p99 {p99:.4f} max {mx:.4f} m{f' (frame-offset {jumps})' if jumps else ''}{'' if ok else '  <-- FAIL'}")
    if not ok and worst:
        worst.sort(key=lambda w: -w[0])
        for d, key, (ha, gb_) in worst[:3]:
            br = ha[3]
            frames = f" (frames {br[0]:.2f},{br[1]:.2f} -> {br[2]:.2f},{br[3]:.2f})" if br else ""
            line += f"\n    {d:.2f} m {key[0]} {key[1]}: host {ha[0]:.2f},{ha[1]:.2f}{frames} guest {gb_[0]:.2f},{gb_[1]:.2f}"
        line += f"\n    units over the limit: {len(worst)}"
    return ok, line, ca
