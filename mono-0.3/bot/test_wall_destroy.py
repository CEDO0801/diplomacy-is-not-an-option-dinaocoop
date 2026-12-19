"""#15: the guest draws a wall (blueprint, host paused so nothing gets built) and then demolishes all its pieces.
Nothing of it may stay on either side (pieces, visuals). Local TCP, A = host, B = guest."""
import time
from start_pair import start
from common import guest_log, visuals
a, b = start()
for st in ("WoodStorage", "StoneStorage"):
    i = a.cmd(f"find {st} 1")["ids"]
    if i: a.cmd(f"set {i} {st} stored 400")
a.cmd("timecmd 2"); time.sleep(1)  # paused: the wall stays a blueprint
def pieces(d):
    out = []
    for e in d.cmd("find SectionBuilding 1000")["ids"].split():
        c = d.cmd(f"comps {e}").get("comps", "")
        if "Unity.Entities.Disabled" in c or "CurrentBuildingForConstruction" in c: continue
        out.append(e)
    return out
pa0, pb0 = set(pieces(a)), set(pieces(b))
b.cmd("cmd ConstructionSelectCommand param 171"); time.sleep(0.8)
b.cmd("mouse 560 340"); time.sleep(0.3); b.click(0, 560, 340); time.sleep(0.8)
for x in (600, 640, 680): b.cmd(f"mouse {x} 340"); time.sleep(0.15)
b.click(0, 680, 340); time.sleep(0.8)
b.click(0, 680, 340, hold=0.04); time.sleep(0.06); b.click(0, 680, 340, hold=0.04); time.sleep(4)
b.click(1, 640, 360); time.sleep(0.5); b.click(1, 640, 360); b.cmd("virtual off"); time.sleep(2)
na, nb = [e for e in pieces(a) if e not in pa0], [e for e in pieces(b) if e not in pb0]
print("new wall pieces: host", len(na), "guest", len(nb))
g = b.cmd("status")["input"]
def spot(d):
    xs = []
    for e in (na if d is a else nb):
        v = d.cmd(f"get {e} Translation").get("value", "")
        n = [float(t) for t in v.replace("float3(", "").replace("f", "").replace(")", "").replace("Value=", "").replace(";", "").split(",")]
        xs.append((n[0], n[2]))
    return sum(x for x, _ in xs) / len(xs), sum(z for _, z in xs) / len(xs)
cx, cz = spot(a)
va0, vb0 = sum(visuals(a, cx, cz, 25)[0].values()), sum(visuals(b, cx, cz, 25)[0].values())
print("visuals with blueprint: host", va0, "guest", vb0)
for e in nb: b.cmd(f"tag {e} + Selected")
time.sleep(0.5); b.cmd("cmd BuildingDestroyCommand late"); time.sleep(1)
for e in nb: b.cmd(f"tag {e} - Selected")
a.cmd("timecmd 3"); time.sleep(6)
la, lb = [e for e in pieces(a) if e not in pa0], [e for e in pieces(b) if e not in pb0]
ca, cb = visuals(a, cx, cz, 25)[0], visuals(b, cx, cz, 25)[0]
diff = {k: (ca.get(k, 0), cb.get(k, 0)) for k in set(ca) | set(cb) if ca.get(k, 0) != cb.get(k, 0) and "animTex" not in k}  # units and animals move
print("after demolish: pieces host", len(la), "guest", len(lb), "| visuals differ:", diff or "none")
ok = na and nb and not la and not lb and not diff
errs = [l.strip()[:160] for p in ("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
print("errors:", len(errs), errs[:2]); print("PASS" if ok and not errs else "FAIL")
