"""Do the guest's units stutter? Driver "jitter" on host (A) and guest (B) over the same window: per unit and frame the
frame-time corrected second difference of the drawn position (mm). Steady walking = ~0, a snap or hitch = spike.
The host's own numbers are the reference (units really stop, turn, collide there too). Guest frame times alongside.
Phases: normal game at normal speed, 2000-unit melee at speed 1 and speed 4. A host, B guest, local TCP.
Usage: jitter_probe.py [N=2000] [seconds=20] [label]"""
import sys, time, threading, json
from start_pair import start

N = int(sys.argv[1]) if len(sys.argv) > 1 else 2000
SECONDS = float(sys.argv[2]) if len(sys.argv) > 2 else 20
LABEL = sys.argv[3] if len(sys.argv) > 3 else "jitter"
a, b = start("test 1")

def both(cmd):
    res = {}
    th = [threading.Thread(target=lambda n, d: res.__setitem__(n, d.cmd(cmd)), args=x) for x in (("A", a), ("B", b))]
    for t in th: t.start()
    for t in th: t.join()
    return res["A"], res["B"]

def phase(name):
    both("frames reset"); both("jitter on")
    time.sleep(SECONDS)
    ja, jb = both("jitter off")
    fa, fb = both("frames")
    out = {"phase": name, "host": ja.get("result"), "guest": jb.get("result"),
           "host_frames": fa.get("result", fa), "guest_frames": fb.get("result", fb)}
    print(json.dumps(out, ensure_ascii=False))
    return out

time.sleep(3)
a.cmd("timecmd 3"); time.sleep(2)
res = [phase("normal")]
import os
if os.environ.get("ONLY_NORMAL"):
    a.cmd("timecmd 4"); time.sleep(3); res.append(phase("normal_fastspeed")); a.cmd("timecmd 3")
    with open(f"D:/coop-test/dinao/logs/jitter_{LABEL}.json", "w", encoding="utf-8") as f: json.dump(res, f, indent=1)
    sys.exit(0)
src = next(it.split()[5] for it in a.cmd("census")["list"].split(";") if it.startswith("enemy ") and it.split()[4] == "1")
print(f"host clones live enemy x {N}:", a.cmd(f"clonemany {src} {N} 1.5").get("ok"))
time.sleep(4)
res.append(phase(f"fight{N}_normalspeed"))
a.cmd("timecmd 4"); time.sleep(3)
res.append(phase(f"fight{N}_fastspeed"))
a.cmd("timecmd 3")
with open(f"D:/coop-test/dinao/logs/jitter_{LABEL}.json", "w", encoding="utf-8") as f: json.dump(res, f, indent=1)
