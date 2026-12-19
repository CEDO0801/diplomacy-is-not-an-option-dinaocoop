"""Manual playtest on one PC: A = host (owner's Steam), B = guest (Steam2 box), joined via the menu actions,
host starts an endless map, then the game is paused so the owner can start playing in B."""
import subprocess, sys, time
from common import boot, until
from drv import wait_port
SANDBOX = r"C:\Program Files\Sandboxie-Plus\Start.exe"
MAP = sys.argv[1] if len(sys.argv) > 1 else "endless:-2"
def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
print(ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A"))
subprocess.Popen([SANDBOX, "/box:Steam2", r"D:\coop-test\dinao\B\DinaoQA-B.exe", "-screen-fullscreen", "0",
                  "-screen-width", "1280", "-screen-height", "720", "-monitor", "2"])
a, b = wait_port(47811, 180), wait_port(47812, 180)
for d in (a, b):
    until(d, lambda s: s.get("scene") == "MainMenu", 150, "main menu")
time.sleep(5)
print("A host:", a.cmd("coopui host").get("result"))
code = a.cmd("coopui mycode").get("result")
print("B join:", b.cmd(f"coopui join {code}").get("result"))
time.sleep(3)
a = boot(47811, MAP)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in game", every=3)
time.sleep(5)
a.cmd("timecmd 2")
print("READY, paused. A:", a.cmd("coopui state").get("result"), "| B:", b.cmd("coopui state").get("result"))
for d in (a, b):
    d.cmd("virtual real")  # hand input to the real mouse/keyboard for the human player
