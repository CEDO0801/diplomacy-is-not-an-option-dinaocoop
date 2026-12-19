"""All building types: the guest places every buildable type the map allows (blueprint), the host builds them, then
each building is compared host vs guest: components (dump) and what is drawn around it (visuals, units excluded).
Prints per type what differs. Local TCP, A = host, B = guest. Usage: test_buildings_all.py [save]"""
import sys, time, json
from start_pair import start
from place import place, pos, ids
from common import visuals, guest_log
a, b = start(sys.argv[1] if len(sys.argv) > 1 else "test 1")
for st in ("WoodStorage", "StoneStorage", "IronStorage", "FoodStorage", "MoneyStorage", "GoldStorage"):
    for i in a.cmd(f"find {st} 20").get("ids", "").split():
        a.cmd(f"set {i} {st} stored 5000")
time.sleep(1)
blist = [x.strip() for x in a.cmd("buildables")["list"].split(";") if x.strip()]
types = [(int(x.split(":")[0]), x.split(":")[1]) for x in blist if not x.endswith(":section")]
types = [t for t in types if t[0] not in (70,) and "gate" not in t[1]]  # town hall: one per map; gates need a wall
print("buildable types:", len(types))
spots = [(x, y) for y in range(250, 480, 75) for x in range(440, 940, 100)]
placed = {}
import os
STOP = int(os.environ.get("STOP_AFTER", "0"))
for obj, mesh in types:
    h = place(a, b, obj=obj, spots=spots)
    if STOP and obj == STOP:
        time.sleep(8); print("guest alive after", obj, b.cmd("status").get("scene"), flush=True); raise SystemExit(0)
    if h: placed[obj] = (mesh, h)
    print(f"  {obj} {mesh}: {'placed ' + h if h else 'not placeable here'}")
a.cmd("timecmd 5")
for _ in range(80):
    time.sleep(3)
    if a.cmd("find InConstruction 500")["count"] == 0: break
a.cmd("timecmd 3"); time.sleep(5)
NOISE = ("LocalToWorld", "Hovered", "PlayingAudioSource", "PotentialAudioSource", "BuildingCacheState", "Selectable", "Child=", "LinkedEntityGroup",
         "WorldRenderBounds", "ChunkWorldRenderBounds", "RenderBounds", "HybridChunkInfo", "PerInstanceCulling", "BuiltinMaterialProperty", "Rotation=", "Translation=")
def comps(d, e):
    out = {}
    for p in d.cmd(f"dump {e}").get("comps", "").split(" ;; "):
        k = p.split("=")[0]
        if any(n.rstrip("=") in k for n in NOISE): continue
        out[k] = p[len(k) + 1:] if "=" in p else ""
    return out
def guest_of(x, z):
    for i in b.cmd("find BuildingBase 3000")["ids"].split():
        try:
            gx, gz = pos(b, i)
        except Exception: continue
        if abs(gx - x) < 0.6 and abs(gz - z) < 0.6: return i
report = {}
for obj, (mesh, h) in placed.items():
    x, z = pos(a, h); g = guest_of(x, z)
    if not g: report[obj] = f"{mesh}: MISSING on guest"; continue
    ca, cb = comps(a, h), comps(b, g)
    only_h = sorted(k.split(".")[-1] for k in set(ca) - set(cb))
    only_g = sorted(k.split(".")[-1] for k in set(cb) - set(ca))
    vals = sorted(k.split(".")[-1] for k in set(ca) & set(cb) if ca[k] != cb[k])
    va, _ = visuals(a, x, z, 7); vb, _ = visuals(b, x, z, 7)
    vd = {k: (va.get(k, 0), vb.get(k, 0)) for k in set(va) | set(vb) if va.get(k, 0) != vb.get(k, 0) and "animTex" not in k}
    report[obj] = {"mesh": mesh, "host_only": only_h, "guest_only": only_g, "values_differ": vals, "visuals_differ": vd}
for obj, r in report.items(): print(obj, json.dumps(r))
json.dump(report, open("D:/coop-test/dinao/logs/buildings_all.json", "w"), indent=1)
errs = [l.strip()[:160] for p in ("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
print("errors:", len(errs), errs[:2])
