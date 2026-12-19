"""Experiment: host loads first, guest loads DELAY seconds later (-> keyframe without reusing its own units, like a
rejoin). Does the guest survive? Usage: exp_late_join.py [DELAY=12]"""
import sys
import time

from common import boot

DELAY = float(sys.argv[1]) if len(sys.argv) > 1 else 12
a = boot(47811, "test 1")
print("host running", flush=True)
time.sleep(DELAY)
b = boot(47812, "test 1")
print("guest running", flush=True)
for i in range(6):
    time.sleep(3)
    try:
        print("guest alive, frame", b.cmd("status").get("frame"), "| host", a.cmd("census").get("counts"), flush=True)
    except Exception as e:
        print("guest gone:", e)
        break
