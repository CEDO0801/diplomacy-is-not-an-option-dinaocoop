"""0.4.0 joincam check: after the keyframe the guest camera must stand near a town hall (cj10/sba2: it stood at a map
corner). Reads the guest's "join camera" log line, then puts the guest camera at a far point (camjump) and re-arms
the check (joincam): the camera must come back to the town hall. A camera near the town hall must stay where it is.
Usage: cam67.py <save> [ignored]"""
import math
import re
import sys
import time

from pair67 import call, start

SAVE = sys.argv[1] if len(sys.argv) > 1 else "sandbox:0"
LOG_B = r"D:\coop-test\dinao-u67\B-rel\BepInEx\dinao_coop.log"
res = []


def r(name, ok, info=""):
    res.append(ok)
    print(f"[{name}] {'PASS' if ok else 'FAIL'} {info}", flush=True)


def joinlines():
    with open(LOG_B, encoding="utf-8", errors="replace") as f:
        return [l.rstrip() for l in f if "join camera" in l]


def cam(d):
    cg = call(d, "buildinfo").get("camground")
    return tuple(float(v.replace(",", ".")) for v in cg.split()) if cg else None


a, b, joined = start(SAVE)
r("join", joined)
if not joined:
    print(f"results: {res.count(True)} pass, {res.count(False)} fail"); sys.exit(1)
time.sleep(5)
jl = joinlines()
print("guest join camera log:", jl[-3:])
r("join camera check ran after the keyframe", len(jl) >= 1, jl[-1] if jl else "no line")
c0 = cam(b)
print("guest camera ground now:", c0, "host:", cam(a))

# near the town hall: re-arm, nothing must move
n = len(joinlines())
call(b, "joincam"); time.sleep(3)
c1 = cam(b); jl = joinlines()
r("camera near the town hall stays", c0 and c1 and math.dist(c0, c1) < 2 and len(jl) > n and "ok" in jl[-1],
  f"{c0} -> {c1}; {jl[-1] if len(jl) > n else 'no new line'}")

# far away: camjump to a corner, re-arm, must come back
fx = c0[0] + 400 if c0 else 400
fz = c0[1] + 400 if c0 else 400
print("camjump:", call(b, f"camjump {fx} {fz}")); time.sleep(2)
cf = cam(b)
print("guest camera ground after camjump:", cf)
n = len(joinlines())
call(b, "joincam"); time.sleep(3)
c2 = cam(b); jl = joinlines()
line = jl[-1] if len(jl) > n else "no new line"
m = re.search(r"moved to the town hall (-?[\d.,]+) (-?[\d.,]+)", line)
r("far camera moves back to the town hall", bool(m) and c2 is not None and c0 is not None and math.dist(c2, c0) < 150,
  f"far {cf} -> {c2}; {line}")
r("far point really was far", cf is not None and c0 is not None and math.dist(cf, c0) > 150, f"{cf} vs {c0}")
print("host still fine:", call(a, "uistate").get("ok"), "guest:", call(b, "uistate").get("ok"))
print(f"results: {res.count(True)} pass, {res.count(False)} fail")
