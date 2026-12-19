"""0.2.8 playtest #4 #13 #9: guest ray while the host's runs and its damage, flying trees, castle soldiers, wave table.
A host, B guest (tcp). Map: the owner's sandbox save."""
import time, re, sys
from start_pair import start
from place import pos
a, b = start("sandbox owner"); a.cmd("res 9000"); time.sleep(1)
res = {}
A, B = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log", "D:/coop-test/dinao/B/BepInEx/dinao_coop.log"
def log(p, s): return [l.strip()[19:] for l in open(p, encoding="utf-8", errors="replace") if s in l]
def sp(d): return next((x.split("=")[1] for x in d.cmd("gs CommonState")["state"].split() if x.startswith("activeSpell")), "?")
pid = a.cmd("prefabs 99")["prefabs"].split()[0].split("(")[0]; a.cmd(f"spawn {pid} -80 0 -80"); time.sleep(5); a.cmd("souls 90000"); time.sleep(1)

# --- waves: change the host's table, the guest's must follow
wa, wb = a.cmd("wavetable"), b.cmd("wavetable"); print("waves host", wa.get("list", "")[:160], "guest", wb.get("list", "")[:160])
if wa.get("n", 0):
    a.cmd("waveset 0 4321.5 7"); time.sleep(2); wa, wb = a.cmd("wavetable"), b.cmd("wavetable")
    print("after", wa["list"][:120], "|", wb["list"][:120]); res["waves"] = wa["list"] == wb["list"] and "4321" in wb["list"]

# --- trees fly on the guest too
X, Z = -11.6, 67.3
for d in (a, b): d.cmd(f"campos {X} {Z}")
time.sleep(1.2)
def trees(d): return {x.split("#")[-1]: tuple(float(v) for v in x.split("|")[2].split(",")) for x in d.cmd(f"visuals {X} {Z} 25")["items"].split(" ;; ") if "|trees|" in x or "tree" in x.lower().split("|")[0]}
tb = trees(b); s = b.cmd(f"toscreen {X} 0 {Z}"); b.cmd(f"mouse {s['x']:.0f} {s['y']:.0f}"); time.sleep(.5)
b.cmd("cmd SpellTypeChangeCommand param 1 late"); time.sleep(1.2); b.cmd("cmd SpellCastCommand late"); time.sleep(.1); b.cmd("cmd SpellCancelCommand late")
t0 = time.time(); hi = {"a": 0, "b": 0}; ta = trees(a)
while time.time() - t0 < 9:
    for k, d, t in (("a", a, ta), ("b", b, tb)):
        n = trees(d)
        for e in n:
            if e in t: hi[k] = max(hi[k], n[e][1] - t[e][1])
    time.sleep(.03)
print("highest flying tree host/guest", hi, "trees left", len(trees(a)), len(trees(b))); res["trees"] = hi["a"] > 1 and hi["b"] > 1 and len(trees(a)) == len(trees(b))

# --- the guest's ray while the host uses its own; without choosing again
def rays(d): return d.cmd("rays")
for d in (a, b): d.cmd("cmd CameraTownHallFocusCommand late")
time.sleep(1.5)
a.cmd("mouse 760 250"); time.sleep(.3); a.cmd("cmd SpellTypeChangeCommand param 6 late"); time.sleep(1); a.cmd("cmd SpellCastCommand late"); time.sleep(.8)
b.cmd("mouse 500 420"); time.sleep(.3); b.cmd("cmd SpellTypeChangeCommand param 6 late"); time.sleep(1); b.cmd("cmd SpellCastCommand late"); time.sleep(.8)
r = rays(a); print("host ray on, guest casts its ray:", r); res["guest ray during host ray"] = r.get("flash") == 2
time.sleep(6); print("both over:", rays(a), sp(a), sp(b))
for k in range(3):  # again and again, choosing once per time as the game asks for it
    b.cmd("cmd SpellTypeChangeCommand param 6 late"); time.sleep(.8); b.cmd("cmd SpellCastCommand late"); time.sleep(1.2)
    n = rays(a).get("flash"); print("ray", k, n); res[f"ray{k}"] = n == 1; b.cmd("cmd SpellCancelCommand late"); time.sleep(1.2)

# --- castle: soldiers up, guest sees the places, moves them out
def th(d):
    for e in d.cmd("find TowerPlaceReference 60").get("ids", "").split():
        if "TownHall" in d.cmd(f"comps {e}").get("comps", ""): return e
    return (d.cmd("find TowerPlaceReference 60").get("ids", "").split() or [None])[0]
ha = th(a); p = pos(a, ha) if ha else None
hb = next((e for e in b.cmd("find TowerPlaceReference 60").get("ids", "").split() if p and all(abs(u - v) < 1 for u, v in zip(pos(b, e), p))), None) if ha else None
print("castle", ha, hb)
if ha and hb:
    for d in (a, b): d.cmd(f"campos {p[0]} {p[1]}")
    time.sleep(1.5)
    ids = b.cmd("find RangeUnit 400").get("ids", "").split()
    ids = [i for i in ids if "Enemy" not in b.cmd(f"comps {i}").get("comps", "")][:3]; print("soldiers", ids)
    for i in ids: b.cmd(f"tag {i} + Selected")
    time.sleep(.6); print(b.cmd(f"cmd UnitToTowerCommand param 0 target {hb} late"))
    def up(d): return d.cmd("find UnitOnTower 60").get("count") or 0
    for k in range(40):
        time.sleep(1)
        if up(a) >= max(1, len(ids)): break
    time.sleep(2); print("on towers host/guest", up(a), up(b), log(B, "stands on a tower")[-2:]); res["castle up"] = up(a) > 0 and up(a) == up(b)
    for i in ids: b.cmd(f"tag {i} - Selected")
    b.cmd(f"tag {hb} + Selected"); time.sleep(1); b.cmd("cmd UnitOutTowerCommand param -1 late"); time.sleep(6); b.cmd(f"tag {hb} - Selected")
    print("after move out host/guest", up(a), up(b)); res["castle out"] = up(a) == 0 and up(b) == 0
errs = [l for q in (A, B) for l in log(q, "ERROR") + [l for l in log(q, "skipped") if "mirror:" not in l]]; print("errors", len(errs), errs[:3])
print(res); print("PASS" if all(res.values()) and not errs else "FAIL")
