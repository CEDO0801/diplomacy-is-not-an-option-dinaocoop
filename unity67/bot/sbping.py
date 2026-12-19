"""diag 2026-12-18: host ping blocked (isOverGui) in sandbox: what covers the host's screen centre? in-game shot only."""
import sys, time
from pair67 import call, st, start
a, b, joined = start(sys.argv[1] if len(sys.argv) > 1 else "sandbox:0")
print("joined", joined)
call(a, "timecmd 3"); time.sleep(3)
for name, d in (("host", a), ("guest", b)):
    call(d, "vin on"); time.sleep(0.5)
    call(d, "vin mouse 640 330"); time.sleep(1)
    print(name, "uistate", str(call(d, "uistate"))[:600])
    print(name, "shot", call(d, f"shot sbping-{name}"))
    print(name, "mpanel", call(d, "mpanel"))
    call(d, "vin off")
