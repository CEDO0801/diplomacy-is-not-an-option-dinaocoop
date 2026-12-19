"""Menu buttons over Steam: both copies start WITHOUT co-op arguments (A on the owner's Steam, B in the Steam2 box).
A presses "host" (driver coopui), B joins with A's co-op code (and the friends list is checked), A loads "test 1";
B must end up in the host's game with the same units. Screenshots of B's menu and in-game status line."""
import subprocess
import time

from common import boot, until
from drv import wait_port
from sync_check import check

SANDBOX = r"C:\Program Files\Sandboxie-Plus\Start.exe"
OUT = "D:/coop-test/dinao/logs"


def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()


ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
time.sleep(4)
print(ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A"))
subprocess.Popen([SANDBOX, "/box:Steam2", r"D:\coop-test\dinao\B\DinaoQA-B.exe", "-screen-fullscreen", "0",
                  "-screen-width", "1280", "-screen-height", "720", "-monitor", "2"])
a, b = wait_port(47811, 180), wait_port(47812, 180)
for d in (a, b):
    until(d, lambda s: s.get("scene") == "MainMenu", 150, "main menu")
time.sleep(5)
print("A host:", a.cmd("coopui host").get("result"))
code = a.cmd("coopui mycode").get("result")
print("B opens join:", b.cmd("coopui openjoin").get("result"))
time.sleep(2)
b.cmd(f"shot {OUT}/menu_guest_join.png")
friends = b.cmd("coopui friends").get("result", "")
ids = [f.split(" ", 1)[0] for f in friends.split(";") if f]
print(f"B friends in DINAO: {len(ids)}, host among them: {code in ids}")
print("B join by code:", b.cmd(f"coopui join {code}").get("result"))
time.sleep(3)
a.cmd(f"shot {OUT}/menu_host.png")
a = boot(47811, "test 1")
t0 = time.time()
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in the host game", every=3)
print(f"guest joined {time.time() - t0:.0f} s after the host started its game")
time.sleep(10)
b.cmd(f"shot {OUT}/menu_guest_ingame.png")
a.cmd("timecmd 2")
time.sleep(2.5)
ok, line, _ = check(a, b, "paused", exact=True)
print(line)
a.cmd("timecmd 3")
print("A:", a.cmd("coopui state").get("result"))
print("B:", b.cmd("coopui state").get("result"))
print("PASS" if ok else "FAIL")
