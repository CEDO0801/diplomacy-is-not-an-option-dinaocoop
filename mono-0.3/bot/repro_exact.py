"""Crash repro with exact positions: the HOST builds obj@x,z in order (as guest builds arrive), the guest must survive.
Usage: repro_exact.py "72@115,70 78@130,55 ... 95@115,105" """
import sys, time
from start_pair import start
from place import ids
items = (sys.argv[1] if len(sys.argv) > 1 else "").split()
a, b = start()
for st in ("WoodStorage", "StoneStorage", "IronStorage", "FoodStorage", "MoneyStorage", "GoldStorage"):
    for i in a.cmd(f"find {st} 20").get("ids", "").split():
        a.cmd(f"set {i} {st} stored 5000")
for it in items:
    obj, xz = it.split("@"); c = xz.split(",")
    before = ids(a)
    a.cmd(f"hostbuild {obj} " + " ".join(c)); time.sleep(4)
    new = ids(a) - before
    try:
        alive = b.cmd("status").get("scene")
    except Exception as e:
        print(it, "built" if new else "NOT built", "-> GUEST DIED", flush=True); break
    print(it, "built" if new else "NOT built", "guest", alive, flush=True)
time.sleep(5)
try: print("end: guest", b.cmd("status").get("scene"))
except Exception: print("end: GUEST DIED")
