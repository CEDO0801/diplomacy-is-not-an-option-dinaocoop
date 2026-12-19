"""A host building of the loaded save disappears without a destroy request (raw destroy): the guest hides its own copy
(disabled). Guest must survive: a disabled ray obstacle must not be re-added to the ray cache every frame. Usage: [n]"""
import sys, time
from start_pair import start
a, b = start()
ids = [x for x in a.cmd("find BuildingBase 400").get("ids", "").split()]
n = int(sys.argv[1]) if len(sys.argv) > 1 else 3
k = 0
for i in ids:
    d = a.cmd(f"dump {i}").get("comps", "")
    if "Child" not in d or "CurrentBuildingForConstruction" in d: continue
    o = [c for c in d.split(" ;; ") if c.startswith("ObjectId")]
    print("kill on host", i, o, a.cmd(f"kill {i}"), flush=True); k += 1
    time.sleep(6)
    try: print("  guest", b.cmd("status").get("scene"), b.cmd("raycache").get("ok"), flush=True)
    except Exception as ex: print("FAIL guest gone:", ex); raise SystemExit(1)
    if k >= n: break
time.sleep(15)
try: print("PASS guest alive", b.cmd("status").get("scene"))
except Exception as ex: print("FAIL guest gone:", ex)
