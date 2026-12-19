"""Host instantiates gravediggers (95); compare the entity + its linked parts on host and guest (guest without Burst)."""
import time
from start_pair import start
from place import pos
a, b = start()
pid = a.cmd("prefabs 95")["prefabs"].split()[0].split("(")[0]
print("host prefabs 95:", a.cmd("prefabs 95")["prefabs"], "| guest prefabs 95:", b.cmd("prefabs 95")["prefabs"])
e = a.cmd(f"spawn {pid} 40 0 130")["entity"]; time.sleep(4)
g = [i for i in b.cmd("find BuildingBase 3000")["ids"].split() if abs(pos(b, i)[0] - 40) < .5 and abs(pos(b, i)[1] - 130) < .5]
print("host", e, "guest", g)
def parts(d, x):
    v = d.cmd(f"dump {x}")["comps"]
    return v
ha, hb = parts(a, e), parts(b, g[0]) if g else ""
sa, sb = set(ha.split(" ;; ")), set(hb.split(" ;; "))
print("HOST ONLY:", [x[:160] for x in sorted(sa - sb)])
print("GUEST ONLY:", [x[:160] for x in sorted(sb - sa)])
print("obstacles host", a.cmd("obstacles all")["list"].count("obj 95"), "guest", b.cmd("obstacles all")["list"].count("obj 95"))
la = [x for x in a.cmd("obstacles all")["list"].split("; ") if "40.0," in x or "pos 4" in x][:6]
lb = [x for x in b.cmd("obstacles all")["list"].split("; ") if "40.0," in x or "pos 4" in x][:6]
print("host obstacles near:", la); print("guest obstacles near:", lb)
