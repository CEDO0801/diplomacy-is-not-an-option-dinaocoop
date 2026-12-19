"""Save/resume test (local TCP). Host A loads "test 1", guest B joins from the menu.
1. The guest saves "coop resume": the save must appear on the host (not on the guest).
2. The host plays on, then loads "coop resume": the guest must follow; after that units and economy must match.
Start A with -coop host and B with -coop guest first."""
import os
import time

from common import boot, until
from drv import wait_port
from sync_check import check

NAME = "coop resume"
LOW = os.path.expandvars(r"%USERPROFILE%\AppData\LocalLow\Door 407")
HOST_DIR = os.path.join(LOW, "DiplomacyIsNotAnOptionQA-A", "DNOPersistentData", "Certex")
GUEST_DIR = os.path.join(LOW, "DiplomacyIsNotAnOptionQA-B", "DNOPersistentData", "Certex")
for d in (HOST_DIR, GUEST_DIR):
    for f in (NAME, NAME + ".dat"):
        if os.path.exists(os.path.join(d, f)):
            os.remove(os.path.join(d, f))

a = boot(47811, "test 1")
b = wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest joined", every=3)
time.sleep(8)
ok = True

print("guest saves:", b.cmd(f"save {NAME}").get("ok"))
time.sleep(8)
on_host = os.path.exists(os.path.join(HOST_DIR, NAME + ".dat"))
on_guest = os.path.exists(os.path.join(GUEST_DIR, NAME + ".dat"))
print(f"save on host: {on_host}, on guest: {on_guest}")
ok &= on_host and not on_guest

a.cmd("timecmd 4")
time.sleep(20)
a.cmd("timecmd 3")
before = a.cmd("census")["counts"]
print("host loads the save")
a.cmd(f"load {NAME}")
for _ in range(60):
    if a.cmd("continue").get("ok"):
        break
    time.sleep(2)
until(a, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 120, "host back in game")
time.sleep(20)  # guest reloads and gets its keyframe
s = b.cmd("status")
print("guest:", s.get("scene"), "timeScale", s.get("timeScale"))
a.cmd("timecmd 2")
time.sleep(2.5)
good, line, ca = check(a, b, "after host load", exact=True)
print(line)
ea, eb = a.cmd("economy")["economy"], b.cmd("economy")["economy"]
print("economy equal:", ea == eb)
print("host units before load:", before)
print("host units after load: ", ca["counts"])
a.cmd("timecmd 3")
ok &= good and ea == eb
print("PASS" if ok else "FAIL")
