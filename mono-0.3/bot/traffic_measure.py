"""0.3.6 step 1: what does the host upload, and how exact are the guest's units (baseline before any change).
Phase 1 normal game ("test 1", normal speed), phase 2 a 2000-unit melee at speed 4. Upload per message kind and per
unit-record part (driver "coopui traffic"), plus position error of the guest's units against the host's units at the
SAME session time (same check as test_units_scale.py). A host, B guest, local TCP (no rate cap).
Usage: traffic_measure.py [N=2000] [seconds=30] [label]"""
import math, sys, time, threading, json
from collections import defaultdict
from start_pair import start

N = int(sys.argv[1]) if len(sys.argv) > 1 else 2000
SECONDS = float(sys.argv[2]) if len(sys.argv) > 2 else 30
LABEL = sys.argv[3] if len(sys.argv) > 3 else "baseline"
a, b = start("test 1")

def both(cmd):
    res = {}
    th = [threading.Thread(target=lambda n, d: res.__setitem__(n, d.cmd(cmd)), args=x) for x in (("A", a), ("B", b))]
    for t in th: t.start()
    for t in th: t.join()
    return res["A"], res["B"]

def groups(c):
    g = defaultdict(list)
    for item in c.get("list", "").split(";"):
        p = item.split()
        if len(p) >= 4: g[(p[0], int(p[1]))].append((float(p[2]), float(p[3])))
    return g

def match(pa, pb, radius=6.0):
    grid = defaultdict(list)
    for j, (x, z) in enumerate(pb): grid[(int(x // 2), int(z // 2))].append(j)
    cand = []
    r = int(math.ceil(radius / 2))
    for i, (x, z) in enumerate(pa):
        cx, cz = int(x // 2), int(z // 2)
        for dx in range(-r, r + 1):
            for dz in range(-r, r + 1):
                for j in grid.get((cx + dx, cz + dz), ()):
                    d = math.hypot(x - pb[j][0], z - pb[j][1])
                    if d <= radius: cand.append((d, i, j))
    cand.sort(); ua, ub, out = set(), set(), []
    for d, i, j in cand:
        if i in ua or j in ub: continue
        ua.add(i); ub.add(j); out.append(d)
    return out, len(pa) - len(ua)

def check():
    a.cmd("history on"); time.sleep(0.8)
    cb = b.cmd("census"); ca = a.cmd(f"censusat {cb['session']}"); a.cmd("history off")
    if not ca.get("ok"): return None
    ga, gb = groups(ca), groups(cb); d, um = [], 0
    for k in set(ga) | set(gb):
        m, u = match(ga.get(k, []), gb.get(k, [])); d += m; um += u
    d.sort()
    if d: print(f"  check session {cb['session']:.3f} drawn {cb.get('drawn', -1):.3f} diff {(cb['session'] - cb.get('drawn', -1)) * 1000:.1f} ms max {d[-1] * 100:.2f} cm", flush=True)
    return len(d), um, (sum(d) / max(1, len(d))), d[int(len(d) * 0.99)] if d else 0, d[-1] if d else 0, sum(1 for x in d if x > 0.011), sum(len(v) for v in ga.values())

def phase(name, secs):
    a.cmd("coopui traffic reset")
    errs = []; end = time.time() + secs
    while time.time() < end:
        c = check()
        if c: errs.append(c)
        time.sleep(1)
    rep = a.cmd("coopui traffic").get("result", "")
    n = max(e[0] for e in errs) if errs else 0
    out = {"phase": name, "units": n, "checks": len(errs), "unmatched": sum(e[1] for e in errs),
           "mean_m": round(max(e[2] for e in errs), 4) if errs else None,
           "p99_m": round(max(e[3] for e in errs), 4) if errs else None,
           "max_m": round(max(e[4] for e in errs), 4) if errs else None,
           "over_1.1cm": sum(e[5] for e in errs), "pairs": sum(e[0] for e in errs),
           "max_per_check": [round(e[4] * 100, 2) for e in errs], "traffic": rep}
    print(json.dumps(out, ensure_ascii=False))
    return out

time.sleep(3)
res = [phase("normal", SECONDS)]
src = next(it.split()[5] for it in a.cmd("census")["list"].split(";") if it.startswith("enemy ") and it.split()[4] == "1")
print(f"host clones live enemy x {N}:", a.cmd(f"clonemany {src} {N} 1.5").get("ok"))
a.cmd("timecmd 4"); time.sleep(3)
res.append(phase(f"fight{N}", SECONDS))
a.cmd("timecmd 3")
with open(f"D:/coop-test/dinao/logs/traffic_{LABEL}.json", "w", encoding="utf-8") as f: json.dump(res, f, indent=1)
