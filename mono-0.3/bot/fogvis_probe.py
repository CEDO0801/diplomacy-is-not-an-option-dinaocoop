"""Playtest 0.3.0 #26: invisible enemies on the guest in the campaign. Map-placed enemies start hidden in fog
(HideUnitInFog = 1); the host's MoveSystem clears it in seen land, the guest's copies must follow. Starts mission 1a
(campmap_probe start, kept running), then compares HideUnitInFog of every host enemy with its guest copy (same place).
A host, B guest. Log: logs/fogvis.jsonl"""
import json, os, subprocess, sys, time
from drv import wait_port
from start_pair import ps
OUT = "D:/coop-test/dinao/logs/fogvis.jsonl"
env = dict(os.environ, CAMP_KEEP="1")
r0 = subprocess.run([sys.executable, "campmap_probe.py", "start"], env=env, capture_output=True, text=True)
if "PASS" not in r0.stdout: print(r0.stdout[-600:]); raise SystemExit("FAIL: mission start")
a = wait_port(47811, 10); b = wait_port(47812, 10)
time.sleep(5)
def units(d):
    out = []
    for i in d.cmd("find HideUnitInFog 3000").get("ids", "").split():
        c = d.cmd(f"comps {i}").get("comps", "")
        if "Components.Enemy=" not in c or "Unity.Entities.Disabled" in c: continue
        v = d.cmd(f"get {i} Translation")["value"]
        x, _, z = [float(t) for t in v.split("(")[1].split(")")[0].replace("f", "").split(",")]
        out.append((x, z, d.cmd(f"get {i} HideUnitInFog")["value"].strip()))
    return out
# put 3 map-placed enemies next to a host citizen (seen land); they keep their guest copies (same entity mapping)
cit = next(p.split() for p in a.cmd("census")["list"].split(";") if p.startswith("citizen"))
cx, cz = float(cit[2]), float(cit[3])
moved = [i for i in a.cmd("find HideUnitInFog 3000").get("ids", "").split() if "Components.Enemy=" in a.cmd(f"comps {i}").get("comps", "")][:8]
for k, i in enumerate(moved):
    a.cmd(f"set {i} Translation Value.x {cx + 3 + k % 4}"); a.cmd(f"set {i} Translation Value.z {cz + 3 + k // 4}")
time.sleep(4)
def pos(d, i):
    v = d.cmd(f"get {i} Translation")["value"]; x, _, z = [float(t) for t in v.split("(")[1].split(")")[0].replace("f", "").split(",")]; return x, z
near = []
for i in b.cmd("find HideUnitInFog 3000").get("ids", "").split():
    x, z = pos(b, i)
    if abs(x - cx) < 15 and abs(z - cz) < 15: near.append((x, z, b.cmd(f"get {i} HideUnitInFog")["value"].strip()))
pairs = []
for i in moved:
    if not a.cmd(f"get {i} HideUnitInFog").get("ok"): continue
    x, z = pos(a, i); va = a.cmd(f"get {i} HideUnitInFog")["value"].strip()
    m = min(near, key=lambda u: (u[0] - x) ** 2 + (u[1] - z) ** 2, default=None)
    pairs.append((va, m[2] if m and abs(m[0] - x) + abs(m[1] - z) < 0.5 else "no copy"))
seen = [p for p in pairs if p[0] == "Value=0;"]
r = {"moved": len(moved), "pairs (host, guest)": pairs, "seen on host": len(seen), "seen on host, hidden on guest": sum(1 for p in seen if p[1] != "Value=0;")}
checks = {"moved enemies are in seen land on the host": len(seen) >= 4, "guest copies are shown too": len(seen) > 0 and r["seen on host, hidden on guest"] == 0}
ok = all(checks.values())
with open(OUT, "a", encoding="utf-8") as f: f.write(json.dumps(dict(off=os.environ.get("DINAO_COOP_OFF", ""), checks=checks, r=r, ok=ok)) + "\n")
print(json.dumps(checks)); print(json.dumps(r)); print("PASS" if ok else "FAIL")
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
