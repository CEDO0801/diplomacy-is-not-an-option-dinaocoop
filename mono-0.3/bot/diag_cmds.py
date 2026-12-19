"""For each building command: the guest (building selected there, nothing selected on the host) issues it; what changes
in the host building's components, and which of those changes the guest does not have. A = host, B = guest (tcp).
Usage: diag_cmds.py [save]"""
import sys, time
from start_pair import start
from place import pos
a, b = start(sys.argv[1] if len(sys.argv) > 1 else "test 1")
for st in ("WoodStorage", "StoneStorage", "IronStorage", "FoodStorage", "MoneyStorage", "GoldStorage"):
    for i in a.cmd(f"find {st} 20").get("ids", "").split():
        a.cmd(f"set {i} {st} stored 5000")
time.sleep(2)
NOISE = ("LocalToWorld", "Hovered", "Audio", "Selectable", "LinkedEntityGroup", "RenderBounds", "HybridChunkInfo",
         "PerInstanceCulling", "BuiltinMaterial", "Child", "ChangeVersion")


def comps(d, e):
    out = {}
    for p in d.cmd(f"dump {e}").get("comps", "").split(" ;; "):
        k = p.split("=")[0].strip().split(".")[-1]
        if any(n in k for n in NOISE): continue
        out[k] = p[len(k) + 1:] if "=" in p else ""
    return out


def table(d):
    r = {}
    for i in d.cmd("find BuildingBase 600")["ids"].split():
        c = comps(d, i)
        if "CurrentBuildingForConstruction" in c: continue
        o = c.get("ObjectId", "").replace("value=", "").strip("; ")
        try: p = pos(d, i)
        except Exception: continue
        r[(o, round(p[0]), round(p[1]))] = i
    return r


ta, tb = table(a), table(b)
types = {}
for k in ta:
    if k in tb: types.setdefault(k[0], k)
print("types:", {t: (len([1 for x in ta if x[0] == t])) for t in types})


def run(key, cmds, label):
    ha, gb = ta[key], tb[key]
    for c in cmds:
        before, gbefore = comps(a, ha), comps(b, gb)
        b.cmd(f"tag {gb} + Selected"); time.sleep(0.6)
        b.cmd(f"cmd {c} late"); time.sleep(2.5)
        after, gafter = comps(a, ha), comps(b, gb)
        b.cmd(f"tag {gb} - Selected"); time.sleep(0.3)
        ch = {k for k in set(before) | set(after) if before.get(k) != after.get(k) and k not in ("Translation", "Rotation")}
        print(f"[{label} obj {key[0]}] {c}: host changed {sorted(ch)}", flush=True)
        for k in sorted(ch):
            same = gafter.get(k) == after.get(k)
            print(f"     {k}: host {str(before.get(k))[:70]} -> {str(after.get(k))[:90]} | guest {'same' if same else str(gafter.get(k))[:90]}")


CMDS = ["BuildingUpgradeCommand", "BuildingCancelUpgradeCommand", "WorkersDistributionLimitChangeCommand param 0",
        "WorkersDistributionLimitChangeCommand param 1", "WorkersDistributionLimitChangeCommand param 2", "WorkersDistributionLimitChangeCommand param 3", "WorkersRadiusChangeCommand param 0", "WorkersRadiusChangeCommand param 1",
        "BuildingConstructionPauseCommand param 0", "SelfProducerPauseCommand", "BuildingAutoRepairCommand"]
for t, key in types.items():
    c = comps(a, ta[key])
    print("==", t, key, "guest-only:", sorted(set(comps(b, tb[key])) - set(c))[:12], "host-only:", sorted(set(c) - set(comps(b, tb[key])))[:12], flush=True)
    names = " ".join(c)
    use = [x for x in CMDS if ("Radius" not in x or "Radius" in names) and ("Limit" not in x or "Employ" in names or "Work" in names)]
    run(key, use, t)
