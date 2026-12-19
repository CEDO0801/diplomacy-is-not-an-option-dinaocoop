"""0.4.1 #74 solo reference (copy A alone, "-coop solo", no co-op session): does the GAME make symbols over buildings
(Components.Indicator entities) at all, and under which condition? Counts the indicator ECS types before and after a
setup (citizens killed = corpses, houses damaged), every 5 s. Usage: ind67.py <save> [x]. Test copies only."""
import sys
import time

from drv import wait_port
from pair67 import call, st

SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"
TYPES = ["Indicator", "IndicatorRequest", "IndicatorReference", "IndicatorPool", "IndicatorViewType", "IndicatorAnchor",
         "IndicatorProxy", "IndicatorViewProxy", "UiIndicatorRequest"]
results = []


def res(name, ok, info=""):
    results.append((name, ok, info))
    print(f"[{name}] {'PASS' if ok is True else 'FAIL' if ok is False else 'INFO'} {info}", flush=True)


def counts(a):
    out = {}
    for t in TYPES:
        r = call(a, f"find {t} 3")
        out[t] = r.get("count") if r.get("ok") else ("?" + str(r.get("error", ""))[:40])
    return out


a = wait_port(47811, 300)
print("A", st(a), flush=True)
end = time.time() + 180
while time.time() < end and not a.cmd("saves").get("ok"):
    time.sleep(2)
print("load:", a.cmd(f"load {SAVE}"), flush=True)
end = time.time() + 240
while time.time() < end:
    r = a.cmd("continue")
    if r.get("ok"):
        break
    s = st(a)
    if r.get("error") == "no loading screen" and s.get("scene") == "GameWorld" and not s.get("loading"):
        break
    time.sleep(2)
time.sleep(8)
print("A", st(a), flush=True)
c0 = counts(a)
res("74 solo: indicator types right after loading", None, c0)
print("bldind:", str(call(a, "bldind"))[:400], flush=True)
cits = call(a, "find Citizen 8").get("ids", "").split()
for e in cits[:5]:
    call(a, f"set {e} Health currentHealth 0")
houses = [h["id"] for h in (call(a, "bldstate 91 40").get("b") or []) if not h.get("con")][:3]
for e in houses:
    call(a, f"set {e} Health currentHealth 5")
print(f"setup: {len(cits[:5])} citizens killed, houses damaged {houses}", flush=True)
# 0.3.7 ERGEBNIS: the "being built" symbols sit over construction sites, so also start a house build (obj 91)
hs = call(a, "bldstate 91 40").get("b") or []
h0 = next((h for h in hs if "x" in h and "z" in h), None)
built = None
if h0:
    import math
    call(a, "cmd ConstructionSelectCommand param 91")
    time.sleep(0.8)
    for r in (14, 20, 26, 32):
        for k in range(8):
            ang = k * math.pi / 4 + r * 0.1
            x, z = h0["x"] + r * math.cos(ang), h0["z"] + r * math.sin(ang)
            call(a, f"ground {x:.2f} {z:.2f}")
            call(a, f"cmd ConstructionMoveCommand pos {x:.2f} {z:.2f} late")
            time.sleep(0.5)
            if call(a, "buildinfo").get("allowed") == "True":
                call(a, "cmd ConstructionBuildCommand late")
                built = (round(x, 1), round(z, 1))
                break
        if built:
            break
    for _ in range(2):
        call(a, "cmd ConstructionCancelCommand late")
        time.sleep(0.4)
    call(a, "ground off")
print(f"setup: house construction started at {built} (house fields {sorted(h0) if h0 else None})", flush=True)
seen = None
for k in range(12):
    time.sleep(5)
    ck = counts(a)
    print(f"t+{5 * (k + 1)} s: {ck}", flush=True)
    if isinstance(ck.get("Indicator"), int) and ck["Indicator"] > 0 and seen is None:
        seen = ck
        print("bldind:", str(call(a, "bldind"))[:600], flush=True)
        print("alerts:", str(call(a, "bldalerts"))[:400], flush=True)
res("74 solo: the game makes Indicator entities (symbols over buildings)", None if seen is None else True,
    f"first seen {seen}" if seen else "none within 60 s after the setup")
print("alerts:", str(call(a, "bldalerts"))[:400], flush=True)
print(f"==== {sum(1 for r in results if r[1] is True)} pass / {sum(1 for r in results if r[1] is False)} fail")
for n, ok, info in results:
    print(f"  {'PASS' if ok is True else 'FAIL' if ok is False else 'INFO'} {n}: {str(info)[:300]}")
