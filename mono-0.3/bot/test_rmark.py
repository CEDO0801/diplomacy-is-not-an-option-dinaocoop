"""0.3.9 owner wish: Alt + left click on a research marks it with a blue frame, both players see it; Alt + click again
removes it; Alt + click never starts the research; a normal click still does. A host, B guest (tcp)."""
import time
from start_pair import start
from common import guest_log
a, b = start()
fails = []
def check(name, cond):
    print(("ok   " if cond else "FAIL ") + name)
    if not cond: fails.append(name)
def rm(d): r = d.cmd("rmark"); return r.get("marked", "").split(), r.get("visible", "").split(), r.get("items", "").split()
def res(d): return d.cmd("research").get("cur")
def altclick(d, rid):
    d.cmd("keydown LeftAlt"); time.sleep(0.2); r = d.cmd(f"rmark click {rid}"); time.sleep(0.2); d.cmd("keyup LeftAlt")
    return r

a.cmd("act ResearchPanel"); time.sleep(1.5); b.cmd("act ResearchPanel"); time.sleep(2)
items = rm(a)[2]
print("items host", len(items), "guest", len(rm(b)[2]))
check("research items found on both", len(items) > 3 and len(rm(b)[2]) > 3)
i1, i2 = items[1], items[2]
r0 = res(a)

print("host alt-click", i1, altclick(a, i1).get("marked")); time.sleep(1.5)
ma, va, _ = rm(a); mb, vb, _ = rm(b); print("host", ma, va, "guest", mb, vb)
check("host mark seen on host", ma == [i1] and i1 in va)
check("host mark seen on guest", mb == [i1] and i1 in vb)
check("alt-click started no research", res(a) == r0)

print("guest alt-click", i2, altclick(b, i2).get("marked")); time.sleep(1.5)
ma, va, _ = rm(a); mb, vb, _ = rm(b); print("host", ma, va, "guest", mb, vb)
check("guest mark added on both", sorted(ma) == sorted([i1, i2]) == sorted(mb) and set(va) == set(vb) == {i1, i2})

a.cmd("shot D:/coop-test/dinao/logs/rmark_host.png"); b.cmd("shot D:/coop-test/dinao/logs/rmark_guest.png"); time.sleep(1)

print("guest alt-click", i1, "again"); altclick(b, i1); time.sleep(1.5)
ma, va, _ = rm(a); mb, vb, _ = rm(b); print("host", ma, va, "guest", mb, vb)
check("guest unmark removed on both", ma == [i2] == mb and va == [i2] == vb)
check("still no research started", res(a) == r0)

# both toggle at nearly the same moment: must end equal
altclick(a, i1); altclick(b, items[3]); time.sleep(4.5)
ma, mb = rm(a)[0], rm(b)[0]; print("after near-simultaneous clicks: host", ma, "guest", mb)
check("simultaneous clicks end equal", sorted(ma) == sorted(mb))

# a normal click (no Alt) still runs the game's own click
b.cmd(f"rmark click {i2}"); time.sleep(3)
print("after guest normal click: research host", res(a), "guest", res(b))
check("normal click still starts a research", res(a) not in (r0, 0, -1, None))
b.cmd("cmd CloseResearchCommand late"); time.sleep(2)

a.cmd("act ResearchPanel"); b.cmd("act ResearchPanel"); time.sleep(2)
check("windows closed -> runs again", float(a.cmd("status").get("timeScale", 0)) > 0)
errs = [l.strip()[:160] for p in ("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l or "research mark" in l and ":" in l.split("research mark")[1][:8]]
print("errors:", len(errs), errs[:3])
print("PASS" if not fails and not errs else f"FAIL {fails}")
