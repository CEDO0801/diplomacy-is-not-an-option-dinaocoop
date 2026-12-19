"""Experiment (single copy A, no co-op): which non-unit components change while the economy runs?
Loads the save, runs at speed 4 for SECONDS, prints the changed component types."""
import sys
import time

from common import boot

SECONDS = float(sys.argv[1]) if len(sys.argv) > 1 else 40
a = boot(47811, "test 1")
time.sleep(2)
print("scan begin:", a.cmd("scan begin").get("entries"), flush=True)
a.cmd("timecmd 4")
time.sleep(SECONDS)
a.cmd("timecmd 2")
time.sleep(1)
d = a.cmd("scan diff").get("diff", "")
for part in d.replace(" | ", ";\n| ").split("; "):
    if part.strip():
        print(part.strip())
