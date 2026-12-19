"""Repro: guest places gravediggers (95); guest crashed when the mirror spawned it (all-buildings test)."""
import sys, time
from start_pair import start
from place import place, pos
a, b = start()
spots = [(x, y) for y in range(250, 480, 75) for x in range(440, 940, 100)]
for n in range(int(sys.argv[1]) if len(sys.argv) > 1 else 4):
    h = place(a, b, obj=95, spots=spots)
    print(n, h, pos(a, h) if h else "", flush=True)
    time.sleep(3)
    print("guest alive", b.cmd("status").get("scene"), flush=True)
