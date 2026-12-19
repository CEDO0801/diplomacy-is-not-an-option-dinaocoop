"""diag 2026-12-18: solo (-coop solo, no co-op systems): does selecting building 146 crash the game itself?"""
import sys, time
from drv import wait_port
from pair67 import call, st
SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"
a = wait_port(47811, 300)
end = time.time() + 180
while time.time() < end and not a.cmd("saves").get("ok"): time.sleep(2)
print("load", a.cmd(f"load {SAVE}"))
end = time.time() + 240
while time.time() < end:
    r = a.cmd("continue")
    if r.get("ok") or (st(a).get("scene") == "GameWorld" and not st(a).get("loading")): break
    time.sleep(2)
time.sleep(8)
print("state", st(a))
for obj in (89, 91, 108, 113, 146, 171):
    print("prefab", obj, call(a, f"bldprefab {obj}"))
