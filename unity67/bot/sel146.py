"""diag 2026-12-18: does ConstructionSelectCommand 146 crash the selecting copy (host first, then guest)?"""
import sys, time
from pair67 import call, st, start
SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"
OBJS = [int(x) for x in (sys.argv[2] if len(sys.argv) > 2 else "146").split(",")]
a, b, joined = start(SAVE)
print("joined", joined)
time.sleep(5)
for name, d in (("host A", a), ("guest B", b)):
    for obj in OBJS:
        print(name, "buildinfo before", str(call(d, "buildinfo"))[:200])
        print(name, "select", obj, call(d, f"cmd ConstructionSelectCommand param {obj}"))
        time.sleep(3)
        print(name, "after", obj, "A", st(a), "B", st(b))
        print(name, "buildinfo", str(call(d, "buildinfo"))[:300])
        call(d, "cmd ConstructionCancelCommand"); time.sleep(1)
