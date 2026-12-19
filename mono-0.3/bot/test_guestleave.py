"""0.2.8 playtest #9: the guest leaves its game (score screen -> menu) while the host goes on: crash. Then the host starts
a new game and the guest must come along. A host, B guest (tcp)."""
import sys, time
from start_pair import start
from common import until
from sync_check import check
a, b = start(); res = {}
def alive():
    try: return b.cmd("status")
    except Exception: return None
if len(sys.argv) > 1 and sys.argv[1] == "units": # many units: more chances for a bad write
    pid = a.cmd("unitprefabs").get("list", "")
print("leave", b.cmd("tomenu"))
t0 = time.time(); s = None
while time.time() - t0 < 25:
    s = alive()
    if s is None: break
    time.sleep(.5)
res["alive"] = s is not None; print("guest after leaving:", s and s.get("scene"), "host", a.cmd("status").get("scene"))
if s:
    res["in menu"] = s.get("scene") == "MainMenu"
    time.sleep(10); res["stays in menu"] = alive().get("scene") == "MainMenu"
    a.cmd("tomenu"); until(a, lambda s: s.get("scene") == "MainMenu", 120, "host in menu")
    for _ in range(30):
        if a.cmd("saves").get("ok"): break
        time.sleep(2)
    print("host starts", a.cmd("endless -3"))
    for _ in range(90):
        if a.cmd("continue").get("ok"): break
        time.sleep(2)
    for _ in range(10):
        if a.cmd("status").get("timeScale", 0) > 0: break
        time.sleep(2)
    else: a.cmd("timecmd 3")
    try: until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 240, "guest in the new game", every=3); res["new game"] = True
    except (SystemExit, OSError) as e: print(e); res["new game"] = False
    if res["new game"]: time.sleep(15); good, line, _ = check(a, b, "new"); print(line); res["equal"] = good
print(res); print("PASS" if all(res.values()) else "FAIL")
