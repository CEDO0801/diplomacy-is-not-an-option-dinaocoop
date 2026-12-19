"""0.2.9 playtest #1: after a defeat the guest clicks its defeat screen before the host does. The game restarted the
mission on the guest alone; the next host load crashed the guest. Now the guest's click does nothing, the guest stays
and follows the host's restart. A host, B guest (tcp). Arg: save (default "sandbox owner")."""
import sys, time
from start_pair import start
from common import until
from sync_check import check
save = sys.argv[1] if len(sys.argv) > 1 else "sandbox owner"
a, b = start(save); res = {}
def alive():
    try: return b.cmd("status")
    except Exception: return None
print("host loses", a.cmd("endmission lose"))
until(b, lambda s: b.cmd("skipwinlose check").get("open"), 120, "guest defeat screen open", every=2)
time.sleep(3)
print("guest clicks", b.cmd("skipwinlose"))
time.sleep(20)
s = alive(); res["guest alive after click"] = s is not None
if s:
    res["guest stayed in the game"] = s.get("scene") == "GameWorld"
    print("host restarts", a.cmd("skipwinlose"))
    try:
        # the old GameWorld stays a moment behind the scene hider: wait for the loader, which waits for "continue"
        until(a, lambda s: s.get("scene") != "GameWorld", 60, "host loading", every=1)
        until(a, lambda s: a.cmd("continue").get("ok"), 180, "host continue", every=3)
        until(a, lambda s: s.get("scene") == "GameWorld", 120, "host in the new game", every=3)
        res["host in the new game"] = True
    except SystemExit as e:
        print(e); res["host in the new game"] = False
    if a.cmd("status").get("timeScale", 0) == 0: a.cmd("timecmd 3")
    try:
        until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 240, "guest in the new game", every=3)
        res["guest follows"] = True
    except (SystemExit, OSError) as e: print(e); res["guest follows"] = False
    if res["guest follows"]:
        for _ in range(8):  # the host's history restarts with the new game: give it time
            time.sleep(10); good, line, _ = check(a, b, "new"); print(line)
            if good or "no host history" not in line: break
        res["equal"] = good
print(res); print("PASS" if all(res.values()) else "FAIL")
