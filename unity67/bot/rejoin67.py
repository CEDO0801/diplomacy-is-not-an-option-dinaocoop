"""0.4.1 guest camera corner hunt: one guest join per call. Call 1 ("first"): host A loads the save, guest B joins
(pair67.start). Later calls ("again <n>"): copy B was restarted by run-rejoin.ps1, the host keeps playing; wait until
the new guest is in the game. Then 25 s for the guest's camera trace, and the result from B's mod log:
JOINCAM <n> ok|moved|none <camera x z> <town hall distance>.
Usage: rejoin67.py <save> first | again <n>"""
import os
import re
import sys
import time

from drv import wait_port
from pair67 import call, st, start

SAVE = sys.argv[1]
MODE = sys.argv[2] if len(sys.argv) > 2 else "first"
N = int(sys.argv[3]) if len(sys.argv) > 3 else 1
LOG = r"D:\coop-test\dinao-u67\B-rel\BepInEx\dinao_coop.log"


def blog(pat):
    try:
        with open(LOG, encoding="utf-8", errors="replace") as f:
            return [ln.rstrip() for ln in f if re.search(pat, ln)]
    except OSError:
        return []


MOUSE = os.environ.get("REJOIN_MOUSE", "")  # park = test cursor in the screen centre (a player's mouse), edge = at 0,30


def park(d):
    if not MOUSE:
        return
    for _ in range(30):
        r_ = call(d, "fakemouse")
        if r_.get("screenW"):
            x, y = (r_["screenW"] / 2, r_["screenH"] / 2) if MOUSE == "park" else (0, 30)
            print(f"  test cursor {MOUSE}: {call(d, f'fakemouse {x:.0f} {y:.0f}')}", flush=True)
            return
        time.sleep(1)
    print("  test cursor: no fakemouse answer", flush=True)


t0 = time.time()
if MODE == "first":
    a, b, joined = start(SAVE)
    park(b)
else:
    a = wait_port(47811, 60)
    b = wait_port(47812, 300)
    park(b)
    joined = False
    end = time.time() + 300
    last = None
    while time.time() < end:
        sb = st(b)
        if sb != last:
            print(f"  B t+{time.time() - t0:4.0f}s {sb}", flush=True)
            last = sb
        if sb.get("scene") == "GameWorld" and not sb.get("loading") and (sb.get("timeScale") or 0) > 0:
            joined = True
            break
        time.sleep(2)
print(f"JOIN {N} {'yes' if joined else 'NO'} after {time.time() - t0:.0f} s; host {st(a)}", flush=True)
if not joined:
    print(f"JOINCAM {N} nojoin")
    sys.exit(1)
time.sleep(25)
jc = blog(r"join camera at")
tr = blog(r"camera trace")
for ln in tr[:40]:
    print("   ", ln[:260])
if not jc:
    print(f"JOINCAM {N} none")
else:
    m = re.search(r"join camera at (-?[\d,\.]+) (-?[\d,\.]+): (?:town hall (\d+) m away, )?(ok|moved|no town hall)", jc[-1])
    kind = "moved" if "moved" in jc[-1] else "ok" if ", ok" in jc[-1] else "other"
    print(f"JOINCAM {N} {kind} {jc[-1].split('] ', 1)[-1][:200]}")
print("host alive", st(a).get("scene"), "guest", st(b))
