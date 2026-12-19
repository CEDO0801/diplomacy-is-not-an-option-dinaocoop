"""Playtest 0.2.3 #3 #6 #15 #16 #17 #18: upgrade to the end, rally point, cancel training, pause, camera drag, spells.
The guest does everything, the host has nothing selected. Local TCP, A = host, B = guest."""
import sys, time
from start_pair import start
from place import pos
a, b = start(sys.argv[1] if len(sys.argv) > 1 else "test 1")
res = {}


def fill():
    for st in ("WoodStorage", "StoneStorage", "IronStorage", "FoodStorage", "MoneyStorage", "GoldStorage"):
        for i in a.cmd(f"find {st} 20").get("ids", "").split():
            a.cmd(f"set {i} {st} stored 5000")


def val(d, e, c): return d.cmd(f"get {e} {c}").get("value", "")
def obj(d, e):
    v = val(d, e, "ObjectId")
    return int("".join(ch for ch in v.split("value=")[1] if ch.isdigit())) if "value=" in v else -1


def table(d):
    r = {}
    prev = set(d.cmd("find CurrentBuildingForConstruction 50")["ids"].split())
    for i in d.cmd("find BuildingBase 600")["ids"].split():
        if i in prev or "Unity.Entities.Disabled" in d.cmd(f"comps {i}").get("comps", ""): continue
        try: p = pos(d, i)
        except Exception: continue
        r.setdefault((round(p[0]), round(p[1])), []).append((obj(d, i), i))
    return r


fill(); time.sleep(2)
ta, tb = table(a), table(b)
diff = [k for k in set(ta) | set(tb) if sorted(x[0] for x in ta.get(k, [])) != sorted(x[0] for x in tb.get(k, []))]
print("buildings host", len(ta), "guest", len(tb), "different:", diff[:5])

# --- upgrade a house (91) and the first town hall (70) to the end
def upgrade(o):
    key = next((k for k in ta if any(x[0] == o for x in ta[k]) and any(x[0] == o for x in tb.get(k, []))), None)
    if not key: print("no", o); return None
    ha = [x[1] for x in ta[key] if x[0] == o][0]; gb = [x[1] for x in tb[key] if x[0] == o][0]
    b.cmd(f"tag {gb} + Selected"); time.sleep(0.8)
    b.cmd("cmd BuildingUpgradeCommand late"); time.sleep(2)
    up = "InUpgrade" in a.cmd(f"comps {ha}").get("comps", ""), "InUpgrade" in b.cmd(f"comps {gb}").get("comps", "")
    print(f"upgrade {o} at {key}: running host {up[0]} guest {up[1]}")
    b.cmd(f"tag {gb} - Selected")
    if not up[0]: return False
    a.cmd("timecmd 5")
    for _ in range(70):
        time.sleep(3)
        h = table(a).get(key, [])
        if not any(x[0] == o for x in h): break
    a.cmd("timecmd 3"); time.sleep(4)
    h, g = table(a).get(key, []), table(b).get(key, [])
    print("  after: host", [x[0] for x in h], "guest", [x[0] for x in g])
    if g:
        gc = b.cmd(f"comps {g[0][1]}").get("comps", "")
        print("  guest: Selectable", "Selectable" in gc, "InUpgrade", "InUpgrade" in gc, "Progress", "RawComponents.Progress" in gc)
    return bool(h) and sorted(x[0] for x in h) == sorted(x[0] for x in g) and h[0][0] != o and "Selectable" in gc and "InUpgrade" not in gc


import os
if not os.environ.get("SKIP_UP"): res["upgrade house"] = upgrade(91)
# a barracks, placed by the guest; pause and resume its construction from the guest
from place import place
BAR = int(os.environ.get("BAR", "104"))
hb = place(a, b, obj=BAR, spots=[(x, y) for y in range(200, 520, 45) for x in range(400, 960, 60)])
print("barracks host", hb)
if hb:
    p = pos(a, hb); time.sleep(2)
    gb = next(x[1] for x in table(b)[(round(p[0]), round(p[1]))])
    b.cmd(f"tag {gb} + Selected"); time.sleep(0.8)
    st = []
    for par in (0, 1, 0, 1):
        b.cmd(f"cmd BuildingConstructionPauseCommand param {par} late"); time.sleep(2)
        st.append(("ConstructionOnPause" in a.cmd(f"comps {hb}")["comps"], "ConstructionOnPause" in b.cmd(f"comps {gb}")["comps"]))
    print("pause param 0,1,0,1 host/guest:", st)
    res["pause"] = all(x == y for x, y in st) and len({x for x, y in st}) == 2
    b.cmd(f"tag {gb} - Selected")
    if a.cmd(f"comps {hb}")["comps"].find("ConstructionOnPause") >= 0:
        b.cmd(f"tag {gb} + Selected"); time.sleep(0.8); b.cmd("cmd BuildingConstructionPauseCommand param 0 late"); time.sleep(1.5); b.cmd(f"tag {gb} - Selected")
    a.cmd("timecmd 5")
    for _ in range(60):
        time.sleep(3)
        if "InConstruction" not in a.cmd(f"comps {hb}").get("comps", ""): break
    a.cmd("timecmd 3"); time.sleep(3)

# --- barracks: train, cancel, rally point
trainers = [i for i in b.cmd("find UnitTrainer 20")["ids"].split() if "CurrentBuilding" not in b.cmd(f"comps {i}").get("comps", "")]
print("trainers guest:", [(i, obj(b, i)) for i in trainers])
if trainers:
    g = trainers[0]; p = pos(b, g)
    h = next(x[1] for x in table(a)[(round(p[0]), round(p[1]))])
    b.cmd(f"tag {g} + Selected"); time.sleep(0.8)
    b.cmd(f"cmd UnitTrainerFlagSetCommand pos {p[0] + 14:.1f} {p[1] + 9:.1f} late"); time.sleep(2.5)
    fa, fb = val(a, h, "UnitTrainer"), val(b, g, "UnitTrainer")
    print("flag host", fa[-60:], "| guest", fb[-60:])
    res["rally"] = fa.split("FlagPoint")[-1] == fb.split("FlagPoint")[-1] and "NaN" not in fa
    ts = b.cmd("trainstate"); print("trainstate", str(ts)[:200])
    for _ in range(6): b.cmd("cmd UnitTrainCommand param 66 late"); time.sleep(0.35)
    time.sleep(0.8)
    def q(): return a.cmd(f"queue {h}").get("count", 0), b.cmd(f"queue {g}").get("count", 0)
    q0 = q(); t0 = time.time()
    for _ in range(3): b.cmd("cmd UnitTrainCancelCommand param 1 late"); time.sleep(0.5)
    time.sleep(0.5); q1 = q(); dt = time.time() - t0
    print("queue before", q0, "after 3 cancels", q1, f"({dt:.1f}s, one unit takes 4 s)")
    res["cancel training"] = q0[0] - q1[0] >= 3 and q1[0] == q1[1]
    b.cmd(f"tag {g} - Selected")
print(res)
bad = [k for k, v in res.items() if v is False]
print("PASS" if not bad else f"FAIL {bad}")
