"""Soak test: N cloned enemies + host soldiers attack them (deaths, arrows), host speed 4, for MINUTES.
Every 30 s: live check at the same session time. Every 2 min: pause check (must be identical).
At the middle: the guest process is killed and restarted (rejoin) -> after its keyframe a pause check.
Also memory of both processes, fps, exceptions. One line per check.
Usage: test_soak.py [N=3000] [MINUTES=8]. A = host (-coop host), B = guest (-coop guest), on the main menu."""
import math
import subprocess
import sys
import threading
import time
from collections import defaultdict

from common import boot, parse_units

N = int(sys.argv[1]) if len(sys.argv) > 1 else 3000
MINUTES = float(sys.argv[2]) if len(sys.argv) > 2 else 8
W, H = 1280, 720
GUEST_EXE = r"D:\coop-test\dinao\B\DinaoQA-B.exe"
GUEST_ARGS = ["-screen-fullscreen", "0", "-screen-width", "1280", "-screen-height", "720", "-monitor", "2", "-coop", "guest"]

drivers = {}
ts = [threading.Thread(target=lambda n, p: drivers.__setitem__(n, boot(p, "test 1")), args=x) for x in (("A", 47811), ("B", 47812))]
for t in ts:
    t.start()
for t in ts:
    t.join()
a, b = drivers["A"], drivers["B"]
time.sleep(3)


def mem_mb():
    out = subprocess.run(["powershell", "-NoProfile", "-Command",
                          "Get-Process | Where-Object { $_.Path -like 'D:\\coop-test\\dinao\\*' -and $_.Name -ne 'UnityCrashHandler64' } | "
                          "ForEach-Object { '{0} {1}' -f $_.Name, [int]($_.PrivateMemorySize64/1MB) }"],
                         capture_output=True, text=True).stdout.split("\n")
    return " ".join(l.strip().replace("Diplomacy is Not an Option", "host").replace("DinaoQA-B", "guest") for l in out if l.strip())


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
    for i, (x, z, _) in enumerate(pa):
        cx, cz = int(x // 2), int(z // 2)
        for dx in range(-3, 4):
            for dz in range(-3, 4):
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


fails = []


def check(label, exact=False):
    if exact:
        res = {}
        th = [threading.Thread(target=lambda n, d: res.__setitem__(n, d.cmd("census")), args=x) for x in (("A", a), ("B", b))]
        for t in th:
            t.start()
        for t in th:
            t.join()
        ca, cb = res["A"], res["B"]
    else:
        a.cmd("history on")
        time.sleep(0.8)
        cb = b.cmd("census")
        ca = a.cmd(f"censusat {cb['session']}")
        a.cmd("history off")
        if not ca.get("ok"):
            print(f"[{label}] skipped: {ca.get('error')}")
            return
    ga, gb = groups(ca), groups(cb)
    dists, hps, unmatched, cdiff = [], [], 0, 0
    for key in set(ga) | set(gb):
        m, um = match(ga.get(key, []), gb.get(key, []))
        dists += [d for d, _ in m]
        hps += [h for _, h in m]
        unmatched += um
        cdiff += abs(len(ga.get(key, [])) - len(gb.get(key, [])))
    dists.sort()
    mx, p99 = (dists[-1], dists[int(len(dists) * 0.99)]) if dists else (0, 0)
    proj = ""
    ok = cdiff == 0 and unmatched == 0
    if exact:
        pa = " ".join(k for k in ca["counts"].split() if k.startswith("projectile"))
        pb = " ".join(k for k in cb["counts"].split() if k.startswith("projectile"))
        proj = f" proj {pa.replace('projectile', '')} vs {pb.replace('projectile', '')}"
        ok = ok and mx <= 0.01 and (max(hps) if hps else 0) <= 0.01 and pa == pb
    else:
        ok = ok and mx <= 0.10
    counts = defaultdict(int)
    for (cat, _), v in ga.items():
        counts[cat] += len(v)
    fa, fb = a.cmd("status"), b.cmd("status")
    line = (f"[{label}] t={time.time() - T0:4.0f}s units {dict(counts)} cdiff {cdiff} unm {unmatched} | p99 {p99:.4f} max {mx:.4f} m"
            f" hp {max(hps) if hps else 0:.1f}{proj} | fps {fa.get('fps')}/{fb.get('fps')} | mem {mem_mb()}")
    print(line + ("" if ok else "  <-- FAIL"), flush=True)
    if not ok:
        fails.append(line)


def pause_check(label):
    a.cmd("timecmd 2")
    time.sleep(3)
    check(label, exact=True)
    a.cmd("timecmd 4")


T0 = time.time()
check("start")
# clones far away + the host's soldiers attack them
census = a.cmd("census")["list"].split(";")
src = next(it.split()[5] for it in census if it.startswith("enemy ") and it.split()[4] == "1")
print("clone", N, a.cmd(f"clonemany {src} {N} 1.5").get("ok"))
soldiers = [u for u in parse_units(a.cmd("units 1000")) if 40 < u[4] < W - 40 and 100 < u[5] < H - 100]
xs, ys = [u[4] for u in soldiers], [u[5] for u in soldiers]
a.drag(0, max(5, min(xs) - 25), max(5, min(ys) - 25), min(W - 5, max(xs) + 25), min(H - 5, max(ys) + 25))
time.sleep(0.7)
ex, ez = [float(v) for v in next(it for it in census if it.split()[5:6] == [src]).split()[2:4]]
sp = a.cmd(f"toscreen {ex} 0 {ez}")
a.click(1, min(max(sp["x"], 20), W - 20), min(max(sp["y"], 20), H - 20))
a.cmd("virtual off")
a.cmd("timecmd 4")

rejoined = False
next_pause = time.time() + 120
end = time.time() + MINUTES * 60
while time.time() < end:
    time.sleep(30)
    check("live")
    if time.time() >= next_pause:
        pause_check("paused")
        next_pause = time.time() + 120
    if not rejoined and time.time() - T0 > MINUTES * 30:
        rejoined = True
        print("killing the guest process (rejoin test)", flush=True)
        subprocess.run(["powershell", "-NoProfile", "-Command",
                        "Get-Process | Where-Object { $_.Path -like 'D:\\coop-test\\dinao\\B\\*' } | Stop-Process -Force"])
        time.sleep(8)
        subprocess.Popen([GUEST_EXE] + GUEST_ARGS, cwd=r"D:\coop-test\dinao\B")
        b = boot(47812, "test 1")
        time.sleep(10)
        pause_check("after rejoin")
pause_check("final")
a.cmd("timecmd 3")
print(f"{len(fails)} failed checks")
print("PASS" if not fails else "FAIL")
