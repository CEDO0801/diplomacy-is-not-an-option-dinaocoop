"""Experiment (single copy A, no co-op): place one building through the UI like a player and record the commands.
Clicks the first build-menu button, moves to a free spot, left-click (build), right-click (leave build mode).
Prints the construction-related command entities the probe logged, and buildings before/after."""
import re
import time

from common import boot

SHOTS = "D:/coop-test/dinao/logs/shots"
a = boot(47811, "test 1")
time.sleep(2)
mark = sum(1 for _ in open("D:/coop-test/dinao/A/BepInEx/dinao_probe.log", encoding="utf-8", errors="replace"))
before = a.cmd("find ConstructionTime 500").get("count")
a.click(0, 752, 615)            # first build-menu button (house) seen in the screenshots
time.sleep(0.8)
a.cmd("mouse 640 300")          # free ground above the centre
time.sleep(0.8)
a.cmd(f"shot {SHOTS}/build-ghost.png")
time.sleep(0.5)
a.click(0, 640, 300)            # place
time.sleep(0.8)
a.click(1, 640, 300)            # leave build mode
time.sleep(1.5)
a.cmd("virtual off")
after = a.cmd("find ConstructionTime 500").get("count")
a.cmd(f"shot {SHOTS}/build-after.png")
print("entities with ConstructionTime before", before, "after", after)
lines = list(open("D:/coop-test/dinao/A/BepInEx/dinao_probe.log", encoding="utf-8", errors="replace"))[mark:]
for l in lines:
    if "NEW" in l and re.search(r"Construction|Building|Select", l) and "BorderPreSelect" not in l:
        print(l.strip()[:260])
