"""Repro of the guest crash: the guest places these building types in this order (the all-buildings test placed
exactly these before the crash at gravediggers 95). Usage: repro_seq.py 72,77,...,95"""
import sys, time
from start_pair import start
from place import place, pos
seq = [int(x) for x in (sys.argv[1] if len(sys.argv) > 1 else "72,77,1511144171,628636454,78,79,584,80,81,93,83,87,91,92,95").split(",")]
a, b = start()
for st in ("WoodStorage", "StoneStorage", "IronStorage", "FoodStorage", "MoneyStorage", "GoldStorage"):
    for i in a.cmd(f"find {st} 20").get("ids", "").split():
        a.cmd(f"set {i} {st} stored 5000")
import os
spots = [(x, y) for y in range(230, 500, 45) for x in range(380, 1000, 50)] if os.environ.get("DENSE") else [(x, y) for y in range(250, 480, 75) for x in range(440, 940, 100)]
for obj in seq:
    try:
        h = place(a, b, obj=obj, spots=spots)
        print(obj, h, pos(a, h) if h else "", flush=True)
    except Exception as e:
        print("GUEST DIED at", obj, e, flush=True); break
time.sleep(6)
try: print("guest alive:", b.cmd("status").get("scene"))
except Exception as e: print("GUEST DIED at the end", e)
