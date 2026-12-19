"""Repro: the guest tries to place a gate (75) on open ground many times (the all-buildings test crashed the guest)."""
import sys, time
from start_pair import start
from place import place
a, b = start()
spots = [(x, y) for y in range(230, 500, 55) for x in range(420, 960, 60)]
for i in range(int(sys.argv[1]) if len(sys.argv) > 1 else 3):
    try:
        print(i, place(a, b, obj=75, spots=spots), flush=True)
    except Exception as e:
        print("guest stopped answering:", e); break
print("guest status:", b.cmd("status").get("scene") if True else "")
