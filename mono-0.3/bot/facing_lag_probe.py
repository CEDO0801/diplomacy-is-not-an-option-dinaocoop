"""Playtest 0.3.0 #25: right drag (formation with facing) on the guest feels laggy. Measures, after the drag is
released, when the units first move on the host and on the guest; first for a drag by the host (reference), then by
the guest. A host, B guest (tcp, local: no real network delay). Log: logs/facinglag.jsonl"""
import json, sys, time
from start_pair import start, ps
OUT = "D:/coop-test/dinao/logs/facinglag.jsonl"
a, b = start(sys.argv[1] if len(sys.argv) > 1 else "sandbox owner")
def units(d):
    out = {}
    for p in d.cmd("census").get("list", "").split(";"):
        f = p.split()
        if f[:2] == ["citizen", "68"]: out[f[5]] = (float(f[2]), float(f[3]))
    return out
def select(d):
    u = units(d); x, z = next(iter(u.values()))
    s = d.cmd(f"toscreen {x} 1 {z}"); d.click(0, int(s["x"]), int(s["y"])); time.sleep(1)
    return d.cmd("selids")["ids"]
def moved(u0, u1): return sum(1 for k, p in u0.items() if k in u1 and abs(u1[k][0] - p[0]) + abs(u1[k][1] - p[1]) > 0.3)
def run(d, n, dx):
    select(d); ua0, ub0 = units(a), units(b)
    d.drag(1, 640 + dx, 360, 640 + dx + 160, 300, steps=12)
    t0 = time.time(); ta = tb = None
    while time.time() - t0 < 6 and (ta is None or tb is None):
        if ta is None and moved(ua0, units(a)): ta = round(time.time() - t0, 2)
        if tb is None and moved(ub0, units(b)): tb = round(time.time() - t0, 2)
    d.cmd("virtual off"); time.sleep(3)
    return {"host moves after": ta, "guest moves after": tb}
r = {"host drag": run(a, "host", -200), "guest drag": run(b, "guest", 200)}
poll = time.time(); units(a); units(b); r["poll cost"] = round(time.time() - poll, 2)
with open(OUT, "a", encoding="utf-8") as f: f.write(json.dumps(r) + "\n")
print(json.dumps(r))
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
