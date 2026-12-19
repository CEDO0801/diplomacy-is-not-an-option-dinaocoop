"""Experiment (single copy A, no co-op): clone a live moving enemy N times, run at speed 4, does the game stay up?
Usage: exp_clone.py [N=2000] [seconds=40]"""
import sys
import time

from common import boot

N = int(sys.argv[1]) if len(sys.argv) > 1 else 2000
SECONDS = float(sys.argv[2]) if len(sys.argv) > 2 else 40
a = boot(47811, "test 1")
time.sleep(2)
src = next(it.split()[5] for it in a.cmd("census")["list"].split(";") if it.startswith("enemy ") and it.split()[4] == "1")
print("clone", src, a.cmd(f"clonemany {src} {N} 1.5"), flush=True)
a.cmd("timecmd 4")
end = time.time() + SECONDS
while time.time() < end:
    time.sleep(5)
    s = a.cmd("status")
    print(f"frame {s.get('frame')} fps {s.get('fps')} counts {a.cmd('census').get('counts')}", flush=True)
a.cmd("timecmd 3")
print("stable")
