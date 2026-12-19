"""Economy mirror test: host and guest economy totals (Current*) and storage sums must match.
Live (at speed 4, values compared while running: small timing differences possible) and paused (must be identical).
A = host (-coop host), B = guest (-coop guest), on the main menu. Usage: test_economy.py [seconds=90]"""
import sys
import threading
import time

from common import boot, guest_log

SECONDS = float(sys.argv[1]) if len(sys.argv) > 1 else 90
drivers = {}
ts = [threading.Thread(target=lambda n, p: drivers.__setitem__(n, boot(p, "test 1")), args=x) for x in (("A", 47811), ("B", 47812))]
for t in ts:
    t.start()
for t in ts:
    t.join()
a, b = drivers["A"], drivers["B"]
time.sleep(3)


def eco(d):
    return dict(kv.split("=") for kv in d.cmd("economy").get("economy", "").split())


def compare(label):
    ea, eb = eco(a), eco(b)
    diff = {k: (ea.get(k), eb.get(k)) for k in sorted(set(ea) | set(eb)) if ea.get(k) != eb.get(k)}
    print(f"[{label}] host {' '.join(f'{k}={v}' for k, v in ea.items())}")
    print(f"[{label}] differences: {diff if diff else 'none'}", flush=True)
    return not diff


ok = True
compare("start")
a.cmd("timecmd 4")
end = time.time() + SECONDS
n = 0
while time.time() < end:
    time.sleep(15)
    n += 1
    if n % 2 == 0:
        a.cmd("timecmd 2")
        time.sleep(2)
        ok &= compare("paused")
        a.cmd("timecmd 4")
    else:
        compare("live")
a.cmd("timecmd 2")
time.sleep(2)
ok &= compare("final paused")
a.cmd("timecmd 3")
for side, path in (("host", "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"), ("guest", guest_log())):
    lines = [l.strip()[19:] for l in open(path, encoding="utf-8", errors="replace") if "mirror" in l]
    print(side, "|", " || ".join(lines[:2] + lines[-1:])[:600])
print("PASS" if ok else "FAIL")
