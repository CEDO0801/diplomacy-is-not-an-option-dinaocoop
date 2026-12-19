"""Steam "Join game" path (both copies without co-op arguments; A = owner's Steam, B = Steam2 box).
1. A hosts: B must see A's rich presence "connect" = "+coopjoin <A id>" (what the Steam friends list offers).
2. A invites B (InviteUserToGame must succeed).
3. B gets the join request (the handler Steam calls when "Join game" is clicked) -> B joins A's game.
4. B is closed and started the way Steam starts a game from "Join game" (connect string on the command line) -> rejoins.
The click in Steam's own UI itself is not automated."""
import subprocess
import time

from common import boot, until
from drv import wait_port
from sync_check import check

SANDBOX = r"C:\Program Files\Sandboxie-Plus\Start.exe"
GUEST = [r"D:\coop-test\dinao\B\DinaoQA-B.exe", "-screen-fullscreen", "0", "-screen-width", "1280", "-screen-height", "720", "-monitor", "2"]


def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()


def in_game(d, what):
    until(d, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, what, every=3)


ok = True
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
time.sleep(4)
print(ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A"))
subprocess.Popen([SANDBOX, "/box:Steam2"] + GUEST)
a, b = wait_port(47811, 180), wait_port(47812, 180)
for d in (a, b):
    until(d, lambda s: s.get("scene") == "MainMenu", 150, "main menu")
time.sleep(5)
print("A host:", a.cmd("coopui host").get("result"))
code = a.cmd("coopui mycode").get("result")
bcode = b.cmd("coopui mycode").get("result")
pres = ""
for _ in range(15):
    pres = b.cmd(f"coopui presence {code}").get("result", "")
    if pres:
        break
    time.sleep(2)
print("1. B sees A's join presence:", pres == f"+coopjoin {code}")
ok &= pres == f"+coopjoin {code}"
inv = a.cmd(f"coopui invite {bcode}").get("result")
print("2. A invites B:", inv)
ok &= inv == "ok"
print("3. B join request:", b.cmd(f"coopui joinrequest {pres}").get("result"))
a = boot(47811, "test 1")
in_game(b, "guest joined after the join request")
time.sleep(8)
a.cmd("timecmd 2"); time.sleep(2.5)
good, line, _ = check(a, b, "after join request", exact=True)
print("  ", line)
a.cmd("timecmd 3")
ok &= good
print("4. B restarted by Steam with the connect string")
ps(r"Get-Process | Where-Object { $_.Path -like 'D:\coop-test\dinao\B\*' } | Stop-Process -Force")
time.sleep(8)
subprocess.Popen([SANDBOX, "/box:Steam2"] + GUEST + ["+coopjoin", code])
b = wait_port(47812, 180)
in_game(b, "guest rejoined from the launch arguments")
time.sleep(8)
a.cmd("timecmd 2"); time.sleep(2.5)
good, line, _ = check(a, b, "after launch join", exact=True)
print("  ", line)
a.cmd("timecmd 3")
ok &= good
print("PASS" if ok else "FAIL")
