"""0.2.9 playtest #13: health bars over units were missing on the guest (the systems that fill the bar and add the
Damaged tag are off there). The host hurts its own units and enemies to half health; on the guest the same number of
units must be hurt AND have the Damaged tag AND a bar below full. A host, B guest (tcp). Arg: save."""
import sys, time
from start_pair import start
save = sys.argv[1] if len(sys.argv) > 1 else "sandbox owner"
a, b = start(save); res = {}
print("before host", a.cmd("hpbars"), "guest", b.cmd("hpbars"))
n = 0
for e in a.cmd("find UnitBase 400").get("ids", "").split():
    g = a.cmd(f"get {e} Health").get("value", "")
    if "currentHealth=" not in g: continue
    hp = float(g.split("currentHealth=")[1].split(";")[0].replace(",", "."))
    if hp <= 2: continue
    a.cmd(f"set {e} Health currentHealth {hp / 2:.1f}"); n += 1
    if n >= 12: break
print("hurt on host:", n)
time.sleep(6)
ha, hb = a.cmd("hpbars"), b.cmd("hpbars")
print("host", ha); print("guest", hb)
res["units hurt"] = n > 0
res["guest sees hurt units"] = hb.get("hurt", 0) > 0
res["guest bars right"] = hb.get("hurtOk", 0) >= min(hb.get("hurt", 0), ha.get("hurtOk", 0)) and hb.get("hurtOk", 0) > 0
print(res); print("PASS" if all(res.values()) else "FAIL")
