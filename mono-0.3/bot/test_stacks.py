"""0.2.9 playtest #14: the guest's storage yards looked empty (the host's showed stacks of wood and stone). The guest
places a storage yard (80), the host finishes it and fills it; the guest's yard must get resource stack children
like the host's. A host, B guest (tcp). Arg: save (default "sandbox owner")."""
import sys, time
from start_pair import start
from place import place
args = [x for x in sys.argv[1:] if x != "-v"]
save = args[0] if args else "sandbox owner"
a, b = start(save); res = {}
for st in ("WoodStorage", "StoneStorage", "FoodStorage"):
    for i in a.cmd(f"find {st} 20").get("ids", "").split(): a.cmd(f"set {i} {st} stored 400")
h = place(a, b, obj=80)
print("placed host", h)
if not h: raise SystemExit("FAIL: storage yard not placed")
a.cmd("timecmd 5")
for _ in range(90):
    time.sleep(2)
    if "InConstruction" not in a.cmd(f"comps {h}")["comps"]: break
a.cmd("timecmd 3"); time.sleep(3)
g = None
for e in b.cmd("find StoneStorage 50").get("ids", "").split():
    if b.cmd(f"get {e} ObjectId").get("value", "").startswith("value=80;"): g = e
print("guest yard", g)
if "-v" in sys.argv:
    print("host comps", a.cmd(f"comps {h}").get("comps"))
    print("guest comps", b.cmd(f"comps {g}").get("comps") if g else None)
    print("guest systems off", b.cmd("sys list").get("result"))
a.cmd(f"set {h} WoodStorage stored 120"); a.cmd(f"set {h} StoneStorage stored 120")
time.sleep(8)
ka, kb = a.cmd(f"kids {h}"), (b.cmd(f"kids {g}") if g else {})
print("host stacks", ka, "| guest", kb)
print("stored host", a.cmd(f"get {h} WoodStorage").get("value"), "guest", b.cmd(f"get {g} WoodStorage").get("value") if g else None)
res["yard built"] = "InConstruction" not in a.cmd(f"comps {h}")["comps"]
res["host has stacks"] = ka.get("n", 0) > 0
res["guest has stacks"] = kb.get("n", 0) > 0 and kb.get("n", 0) >= ka.get("n", 0) * 0.8
print(res); print("PASS" if all(res.values()) else "FAIL")
