"""Running copies (host A + guest B in a game): live checks at the fastest speed until one fails, then follow the
3 worst units on host (pos) and guest (coopmap) for a few seconds."""
import re, time
from drv import Driver
import sync_check as sc

a, b = Driver(47811), Driver(47812)
a.cmd("timecmd 5")
end = time.time() + 600
while time.time() < end:
    a.cmd("history on"); time.sleep(0.8)
    cb = b.cmd("census"); ca = a.cmd(f"censusat {cb.get('session')}"); a.cmd("history off")
    if not ca.get("ok"):
        continue
    ga, gb = sc.groups(ca), sc.groups(cb)
    bad = []
    for key in set(ga) | set(gb):
        m, _ = sc.match(ga.get(key, []), gb.get(key, []))
        bad += [(d, key, pr[0][4]) for d, _, _, pr in m if d > 0.1]
    if not bad:
        time.sleep(2); continue
    bad.sort(key=lambda x: -x[0])
    print(f"session {cb.get('session'):.2f}: {len(bad)} units over 0.1 m; following {[(round(d, 2), k[1], i) for d, k, i in bad[:3]]}")
    ids = [i for _, _, i in bad[:3]]
    for k in range(12):
        hp = a.cmd("pos " + " ".join(ids))["pos"]
        gp = " | ".join(re.sub(r"float3\(([-\d.]+)f, [-\d.]+f, ([-\d.]+)f\)", r"\1,\2", b.cmd("coopmap " + i).get("pos", "?")) for i in ids)
        print(f"  t+{k * 0.5:.1f}s host {hp}   guest {gp}")
        time.sleep(0.5)
    break
a.cmd("timecmd 3")
