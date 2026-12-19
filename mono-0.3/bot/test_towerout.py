"""0.2.9 playtest #5: the guest's tower "move out" button did nothing. The button makes TowerActionSwitchCommand
(param 50), which only switches the clicking player's UI into "pick a spot"; the ground click then makes
UnitOutTowerCommand. Real flow on the guest: soldiers up the castle, castle selected, button, ground click.
The host's soldiers must come down. A host, B guest (tcp). Arg: save (default "sandbox owner")."""
import sys, time
from start_pair import start
from place import pos
HOSTLOG = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"
def log(path, s):
    try: return [l.rstrip() for l in open(path, encoding="utf-8", errors="replace") if s in l]
    except OSError: return []
save = sys.argv[1] if len(sys.argv) > 1 else "sandbox owner"
a, b = start(save); res = {}
def th(d):
    for e in d.cmd("find TowerPlaceReference 60").get("ids", "").split():
        if "TownHall" in d.cmd(f"comps {e}").get("comps", ""): return e
    return (d.cmd("find TowerPlaceReference 60").get("ids", "").split() or [None])[0]
ha = th(a); p = pos(a, ha) if ha else None
hb = next((e for e in b.cmd("find TowerPlaceReference 60").get("ids", "").split() if p and all(abs(u - v) < 1 for u, v in zip(pos(b, e), p))), None) if ha else None
print("castle", ha, hb)
if not (ha and hb): raise SystemExit("FAIL: no castle with tower places")
for d in (a, b): d.cmd(f"campos {p[0]} {p[1]}")
time.sleep(1.5)
ids = [i for i in b.cmd("find RangeUnit 400").get("ids", "").split() if "Enemy" not in b.cmd(f"comps {i}").get("comps", "")][:3]
print("soldiers", ids)
for i in ids: b.cmd(f"tag {i} + Selected")
time.sleep(.6); b.cmd(f"cmd UnitToTowerCommand param 0 target {hb} late")
def up(d): return d.cmd("find UnitOnTower 60").get("count") or 0
for _ in range(40):
    time.sleep(1)
    if up(a) >= max(1, len(ids)): break
time.sleep(2); n0 = up(a); print("on towers host/guest", n0, up(b)); res["soldiers up"] = n0 > 0
for i in ids: b.cmd(f"tag {i} - Selected")
nlog = len(log(HOSTLOG, "UnitOutTowerCommand"))
b.cmd(f"tag {hb} + Selected"); time.sleep(1)
b.cmd("cmd TowerActionSwitchCommand param 50 late"); time.sleep(1)  # the button
b.cmd("mouse 760 460"); time.sleep(.4); b.click(0, 760, 460); time.sleep(8)  # the spot on the ground
b.cmd(f"tag {hb} - Selected"); b.cmd("virtual off")
outs = log(HOSTLOG, "UnitOutTowerCommand")[nlog:]
print("host got", outs[-1:] if outs else "no UnitOutTowerCommand")
print("after move out host/guest", up(a), up(b))
res["host got move out"] = bool(outs)
res["soldiers down"] = up(a) < n0 and up(b) == up(a)
print(res); print("PASS" if all(res.values()) else "FAIL")
