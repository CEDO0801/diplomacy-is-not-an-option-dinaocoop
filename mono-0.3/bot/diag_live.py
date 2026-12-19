"""Live accuracy diagnosis on running copies (after test_units_scale): error histogram and worst units per category."""
import math, threading, time
from collections import defaultdict, Counter
from drv import Driver

a, b = Driver(47811), Driver(47812)


def groups(c):
    g = defaultdict(list)
    for item in c.get("list", "").split(";"):
        p = item.split()
        if len(p) >= 4:
            g[(p[0], int(p[1]))].append((float(p[2]), float(p[3]), item))
    return g


def match(pa, pb, radius=8.0):
    cand = []
    for i, (x, z, _) in enumerate(pa):
        for j, (u, v, _) in enumerate(pb):
            if abs(x - u) <= radius and abs(z - v) <= radius:
                d = math.hypot(x - u, z - v)
                if d <= radius:
                    cand.append((d, i, j))
    cand.sort()
    ua, ub, out = set(), set(), []
    for d, i, j in cand:
        if i in ua or j in ub:
            continue
        ua.add(i); ub.add(j); out.append((d, pa[i][2], pb[j][2]))
    return out


a.cmd("timecmd 4")
time.sleep(3)
for k in range(3):
    a.cmd("history on"); time.sleep(0.8)
    cb = b.cmd("census"); ca = a.cmd(f"censusat {cb['session']}"); a.cmd("history off")
    if not ca.get("ok"):
        print("no history", ca.get("error")); continue
    ga, gb = groups(ca), groups(cb)
    allm = []
    for key in set(ga) | set(gb):
        allm += [(m[0], key, m[1], m[2]) for m in match(ga.get(key, []), gb.get(key, []))]
    allm.sort(key=lambda x: -x[0])
    hist = Counter(("<1cm" if d < .01 else "<10cm" if d < .1 else "<0.5m" if d < .5 else "<1m" if d < 1 else ">=1m") for d, *_ in allm)
    bycat = Counter(key[0] for d, key, *_ in allm if d >= 0.5)
    print(f"check {k}: n {len(allm)} {dict(hist)} | >=0.5m by cat {dict(bycat)}")
    for d, key, ia, ib in allm[:4]:
        print(f"   {d:.2f} m  host[{ia}]  guest[{ib}]")
    time.sleep(1)
a.cmd("timecmd 3")
