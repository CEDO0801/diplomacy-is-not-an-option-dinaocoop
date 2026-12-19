"""Alt + right drag pans the camera with units selected, and the game gets no move order (owner's wish 2026-12-07,
feature "altdrag"). Control: a plain right drag with units selected stays the game's move order (camera still).
Host and guest. A host, B guest (tcp)."""
import sys, time
from start_pair import start, ps
a, b = start(sys.argv[1] if len(sys.argv) > 1 else "sandbox owner"); res = {}
def units(d):
    out = {}
    for p in d.cmd("census").get("list", "").split(";"):
        f = p.split()
        if f[:2] == ["citizen", "68"]: out[f[5]] = (float(f[2]), float(f[3]))
    return out
def cam(d): c = d.cmd("toscreen 0 0 0"); return round(c["x"]), round(c["y"])
def select(d):
    u = units(d); x, z = next(iter(u.values()))
    s = d.cmd(f"toscreen {x} 1 {z}"); d.click(0, int(s["x"]), int(s["y"])); time.sleep(1)
    return d.cmd("selids")["ids"]
def run(d, n, alt):
    sel = select(d); u0 = units(d); c0 = cam(d)
    if alt: d.cmd("keydown LeftAlt"); time.sleep(.2)
    d.drag(1, 640, 360, 420, 260, steps=20)
    if alt: d.cmd("keyup LeftAlt")
    time.sleep(4); u1 = units(d); c1 = cam(d)
    moved = sum(1 for k, p in u0.items() if k in u1 and abs(u1[k][0] - p[0]) + abs(u1[k][1] - p[1]) > 1.0)
    print(n, "alt" if alt else "plain", "sel", (sel or "-")[:40], "cam", c0, "->", c1, "units moved", moved)
    return bool(sel), c0 != c1, moved
for d, n in ((a, "host"), (b, "guest")):
    s, c, m = run(d, n, False)
    res[n + " plain: selected"] = s; res[n + " plain: camera still"] = not c; res[n + " plain: order given"] = m > 0
    s, c, m = run(d, n, True)
    res[n + " alt: selected"] = s; res[n + " alt: camera moved"] = c; res[n + " alt: no order"] = m == 0
res["guest alive"] = b.cmd("status").get("scene") == "GameWorld"
print(res); print("PASS" if all(res.values()) else "FAIL")
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
