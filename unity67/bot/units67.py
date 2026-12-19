"""0.4.0 sync check with two copies: after the join, every ROUND seconds a live unit check (guest census against the
host's history at the guest's drawn time) and every third round a paused check (host pauses, both censuses and the
economy must match exactly), then the host resumes. Usage: units67.py <save> <minutes>"""
import sys
import time

import sync_check
from pair67 import call, economy, st, start

SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"
MINUTES = float(sys.argv[2]) if len(sys.argv) > 2 else 5
ROUND = 20

a, b, joined = start(SAVE)
if not joined:
    print("FAIL (no join)")
    sys.exit(1)
time.sleep(8)  # first full state + keyframe
call(a, "frames"); call(b, "frames")
fails, checks, end, n = [], 0, time.time() + MINUTES * 60, 0
while time.time() < end:
    n += 1
    sa, sb = st(a), st(b)
    if sa.get("dead") or sb.get("dead") or sb.get("scene") != "GameWorld":
        fails.append(f"round {n}: copy down A {sa} B {sb}")
        break
    try:
        ok, line, _ = sync_check.check(a, b, f"live {n}", exact=False, live_max=0.10)
    except Exception as e:  # noqa: BLE001
        ok, line = False, f"[live {n}] error {type(e).__name__}: {e}"
    checks += 1
    print(line)
    if not ok:
        fails.append(line.splitlines()[0])
    if n % 3 == 0:
        print("  pause:", call(a, "timecmd 2"))
        time.sleep(3)
        print("  clocks: A", call(a, "sessiontime"), "B", call(b, "sessiontime"), "B status", st(b))
        try:
            ok, line, _ = sync_check.check(a, b, f"paused {n}", exact=True)
        except Exception as e:  # noqa: BLE001
            ok, line = False, f"[paused {n}] error {type(e).__name__}: {e}"
        checks += 1
        print(line)
        if not ok:
            fails.append(line.splitlines()[0])
        ea, ra = economy(a)
        eb, rb = economy(b)
        diff = {k: (ea.get(k), eb.get(k)) for k in sorted(set(ea) | set(eb)) if ea.get(k) != eb.get(k)}
        checks += 1
        print(f"[economy {n}] A {ra.get('economy', ra)}")
        if diff:
            print(f"[economy {n}] B differs: {diff}  <-- FAIL")
            fails.append(f"economy {n}: {diff}")
        else:
            print(f"[economy {n}] B same ({len(ea)} types)")
        print("  resume:", call(a, "timecmd 3"))
        time.sleep(2)
    time.sleep(ROUND)
print("A frames:", call(a, "frames"))
print("B frames:", call(b, "frames"))
print(f"checks {checks}, fails {len(fails)}")
for f in fails[:20]:
    print("  ", f)
print("PASS" if not fails and checks > 0 else "FAIL")
