"""The guest casts spells: host must spend the resource and create the effect; guest resource equals the host's. test 1"""
import sys, time
from start_pair import start
a, b = start()
def eco(d): return d.cmd("economy")["economy"]
def cnt(d, t): return d.cmd(f"find {t} 50").get("count")
print(a.cmd("souls 900")); time.sleep(1)
pid = a.cmd("prefabs 99")["prefabs"].split()[0].split("(")[0]
print("obelisk", a.cmd(f"spawn {pid} 40 0 130")); time.sleep(6)
print("state", [x for x in a.cmd("gs CommonState")["state"].split() if "obelisk" in x], [x for x in b.cmd("gs CommonState")["state"].split() if "obelisk" in x])
import re
def souls(d): return re.search(r"CurrentSouls=(\d+)", eco(d)).group(1)
print("souls", souls(a), souls(b))
for ty in (3, 2, 1):
    b.cmd("mouse 620 330"); time.sleep(.5)
    u0 = (a.cmd("units 1").get("count"), b.cmd("units 1").get("count"))
    b.cmd(f"cmd SpellTypeChangeCommand param {ty} late"); time.sleep(1.2)
    print("type", ty, "guest SpellTarget", cnt(b, "SpellTarget"))
    b.cmd("cmd SpellCastCommand late"); time.sleep(0.15)
    print("   host SummonSpell", cnt(a, "SummonSpell"), "SpellEffect", cnt(a, "SpellEffect"), "target host", cnt(a, "SpellTarget"), "guest", cnt(b, "SpellTarget"))
    time.sleep(12)
    print("   units", u0, "->", (a.cmd("units 1").get("count"), b.cmd("units 1").get("count")))
    print("   souls host/guest", souls(a), souls(b), "units all", a.cmd("find MoveHeading 5000").get("count"), b.cmd("find MoveHeading 5000").get("count"))
