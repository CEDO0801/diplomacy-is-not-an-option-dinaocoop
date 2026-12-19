"""Citizen tag on spawned puppets (feature "citizentag", 2026-12-07). Trained soldiers keep Citizen on the host; a guest
puppet built from the unit prefab had none (test_defeatclick countdiff after a restart, random). Here: the host clones
live archers that carry Citizen (clonemany copies a fully set-up unit; a raw prefab spawn crashed the host), so the
guest must build new puppets from the prefab. Per-category counts of ObjectId 68 must match. A host, B guest (tcp)."""
import sys, time
from start_pair import start, ps
from sync_check import groups
save = sys.argv[1] if len(sys.argv) > 1 else "sandbox owner"
a, b = start(save); res = {}
def cats(d):
    g = groups(d.cmd("census")); return {k[0]: len(v) for k, v in g.items() if k[1] == 68}
src = [p.split() for p in a.cmd("census").get("list", "").split(";") if p.split()[:2] == ["citizen", "68"]]
print("before host", cats(a), "guest", cats(b))
print("clone", a.cmd(f"clonemany {src[0][5]} 6 1.5"))
time.sleep(6)
ha, gb = cats(a), cats(b); print("after host", ha, "guest", gb)
res["host has more citizen archers"] = ha.get("citizen", 0) >= len(src) + 6
res["guest counts equal"] = ha == gb
res["guest alive"] = b.cmd("status").get("scene") == "GameWorld"
print(res); print("PASS" if all(res.values()) else "FAIL")
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
