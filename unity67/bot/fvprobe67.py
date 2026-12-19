"""0.4.1 #52/#53 solo probe (copy A alone, "-coop solo"): how does the 6.7 game hide the formation view pool
(FormationViewPriority, ObjectId 297)? In units6 all 100 host views had LocalTransform.Scale > 0 before any drag.
Reads per view: Scale, AlphaMul, component set; before, during and after a test-API drag. Test copies only."""
import sys
import time
from collections import Counter

from drv import wait_port
from pair67 import call, st

SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"


def views(a):
    r = call(a, "find FormationViewPriority 400")
    return r.get("ids", "").split() if r.get("ok") else []


def sample(a, ids, tag):
    sc, al, comps = Counter(), Counter(), Counter()
    per = {}
    for i in ids:
        s = call(a, f"get {i} LocalTransform Scale").get("value")
        m = call(a, f"get {i} FormationViewAlphaMul Value").get("value")
        cs = call(a, f"comps {i}").get("comps", "")
        sc[str(s)] += 1
        al[str(m)] += 1
        comps[cs] += 1
        per[i] = (s, m, cs)
    print(f"--- {tag}: {len(ids)} views; scale {dict(sc.most_common(6))}; alpha {dict(al.most_common(6))}", flush=True)
    base = None
    for cs, k in comps.most_common():
        s = set(cs.split())
        if base is None:
            base = s
            print(f"    comps x{k}: {cs[:900]}", flush=True)
        else:
            print(f"    comps x{k}: +{sorted(s - base)} -{sorted(base - s)}", flush=True)
    print("    ufv:", call(a, "ufv"), flush=True)
    return per


a = wait_port(47811, 300)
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
ids = views(a)
print("first api check:", call(a, f"get {ids[0]} LocalTransform Scale") if ids else "no views", flush=True)
print("raw before:", call(a, "ufv raw"), flush=True)
before = {}
units = call(a, "uarmy 20").get("units", [])
print(f"army: {len(units)}", flush=True)
if units:
    for u in units[:6]:
        call(a, f"tag {u['id']} + Selected")
    time.sleep(0.8)
    print("selupd:", call(a, "selupd"), flush=True)
    time.sleep(0.5)
    x, z = units[0]["x"], units[0]["z"]
    print("drag:", call(a, f"udrag start {x + 10:.1f} {z:.1f} {x + 10:.1f} {z + 10:.1f} frames 600"), flush=True)
    for k in range(4):
        time.sleep(1)
        print(f"raw during t+{k + 1}:", call(a, "ufv raw"), flush=True)
    call(a, "udrag stop")
    time.sleep(3)
    print("raw after:", call(a, "ufv raw"), flush=True)
print("==== probe done")
