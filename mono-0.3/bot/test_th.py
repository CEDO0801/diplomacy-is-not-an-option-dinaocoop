"""0.2.7 playtest #6: after the town hall's upgrade to level 2 the guest could not click it. A host, B guest (tcp)."""
import time, sys
from start_pair import start
from place import pos
a, b = start(sys.argv[1] if len(sys.argv) > 1 else "test 1"); a.cmd("res 9000"); time.sleep(2)
def obj(d, e):
    v = d.cmd(f"get {e} ObjectId").get("value", ""); return int("".join(c for c in v.split("value=")[1] if c.isdigit())) if "value=" in v else -1
def halls(d):
    out = []
    for i in d.cmd("find BuildingBase 600")["ids"].split():
        c = d.cmd(f"comps {i}").get("comps", "")
        if "Unity.Entities.Disabled" in c: continue
        if "TownHall" in c or obj(d, i) == 70: out.append((i, obj(d, i)))
    return out
def click(d):
    d.cmd("cmd CameraTownHallFocusCommand late"); time.sleep(2)
    h = halls(d)
    if not h: return "no hall"
    p = pos(d, h[0][0]); s = d.cmd(f"toscreen {p[0]} 0 {p[1]}")
    d.cmd(f"tag {h[0][0]} - Selected"); time.sleep(.5)
    x, y = s.get("x", 640), s.get("y", 360)
    r = {}
    for dx, dy in ((0, 0), (0, 30), (0, 60), (-30, 10), (30, 10)):
        d.click(0, x + dx, y + dy); time.sleep(.8)
        r[(dx, dy)] = d.cmd("selids")
        if h[0][0] in str(r[(dx, dy)]): d.cmd("virtual off"); return "ok"
    d.cmd("virtual off"); return f"NOT selected {h} {r}"
print("before", halls(a), halls(b), "click host", click(a), "guest", click(b))
hb = halls(b)[0][0]; ha = halls(a)[0]
b.cmd(f"tag {hb} + Selected"); time.sleep(.8); b.cmd("cmd BuildingUpgradeCommand late"); time.sleep(2); b.cmd(f"tag {hb} - Selected")
print("upgrade running", "InUpgrade" in a.cmd(f"comps {ha[0]}").get("comps", ""))
a.cmd("timecmd 5")
for _ in range(90):
    time.sleep(3)
    h = halls(a)
    if h and h[0][1] != ha[1]: break
a.cmd("timecmd 3"); time.sleep(8)
print("after", halls(a), halls(b))
ra, rb = click(a), click(b); print("click host", ra, "guest", rb)
ca = set(a.cmd(f"comps {halls(a)[0][0]}")["comps"].split()); cb = set(b.cmd(f"comps {halls(b)[0][0]}")["comps"].split())
print("only host", sorted(ca - cb)); print("only guest", sorted(cb - ca))
print("bounds", a.cmd(f"get {halls(a)[0][0]} BuildingBase").get("value", "")[:300], b.cmd(f"get {halls(b)[0][0]} BuildingBase").get("value", "")[:300])
print("PASS" if rb == "ok" else "FAIL")
