"""Playtest 0.3.1 #25: turning the formation preview (green circles) on the guest stutters. The guest selects its
citizens' army... (any units), holds the right button and turns the drag in a half circle for ~3 s. The guest logs
how often the mirrored preview changed ("formation preview: N changes in T s"). A host, B guest (tcp, local: no net
delay). Control: DINAO_COOP_OFF=fvfast (10/s). Log: logs/fvrate.jsonl"""
import json, math, os, re, time
from start_pair import start, ps
from common import guest_log
OUT = "D:/coop-test/dinao/logs/fvrate.jsonl"
a, b = start("test 1")
def units(d):
    out = {}
    for p in d.cmd("census").get("list", "").split(";"):
        f = p.split()
        if f[:2] == ["citizen", "68"]: out[f[5]] = (float(f[2]), float(f[3]))
    return out
u = units(b); x, z = next(iter(u.values()))
s = b.cmd(f"toscreen {x} 1 {z}"); b.click(0, int(s["x"]), int(s["y"])); time.sleep(1)
N = int(os.environ.get("FV_N", "1"))
if N > 1:  # tag up to N army units (the playtest had 14)
    for i in b.cmd("find Selected 100").get("ids", "").split(): b.cmd(f"tag {i} - Selected")
    k = 0
    for i in b.cmd("find UnitBase 400").get("ids", "").split():
        c = b.cmd(f"comps {i}").get("comps", "")
        if "Components.Enemy=" not in c and ("MeleeUnit" in c or "RangeUnit" in c) and "Disabled" not in c:
            b.cmd(f"tag {i} + Selected"); k += 1
            if k >= N: break
    time.sleep(0.5)
nsel = len(b.cmd("find Selected 100").get("ids", "").split())
GL = guest_log(); n0 = sum(1 for _ in open(GL, encoding="utf-8", errors="replace"))
cx, cy, rad = 640, 360, 150
FA, FB = a.cmd("status").get("fps"), b.cmd("status").get("fps")
b.cmd(f"mouse {cx + rad} {cy}"); time.sleep(0.1)
b.cmd("down 1"); t0 = time.time()
for i in range(1, 151):
    ang = math.pi * i / 150
    b.cmd(f"mouse {cx + rad * math.cos(ang):.0f} {cy + rad * math.sin(ang):.0f}")
    time.sleep(0.005)
b.cmd("up 1"); dur = round(time.time() - t0, 2)
b.cmd("virtual off"); time.sleep(3)
new = [l.strip()[19:] for i, l in enumerate(open(GL, encoding="utf-8", errors="replace")) if i >= n0 and "formation preview:" in l]
m = re.search(r"(\d+) changes in ([\d.]+) s", new[-1]) if new else None
r = {"selected": nsel, "drag s": dur, "lines": new[-2:], "changes": int(m.group(1)) if m else 0, "secs": float(m.group(2)) if m else 0}
r["mouse moves per s"] = round(150 / dur, 1)
r["fps host, guest"] = [FA, FB]
r["per s"] = round(r["changes"] / r["secs"], 1) if r["secs"] else 0
checks = {"guest preview shown": r["changes"] > 0, "preview changes >= 20/s while turning": r["per s"] >= 20}
ok = all(checks.values())
with open(OUT, "a", encoding="utf-8") as f: f.write(json.dumps(dict(off=os.environ.get("DINAO_COOP_OFF", ""), checks=checks, r=r, ok=ok)) + "\n")
print(json.dumps(checks)); print(json.dumps(r)); print("PASS" if ok else "FAIL")
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
