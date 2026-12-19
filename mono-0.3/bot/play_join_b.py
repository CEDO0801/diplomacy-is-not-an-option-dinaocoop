"""Manual playtest helper: (re)start guest B in the Steam2 box (Steam2 must be logged in) and join host A, which may
already be in a game."""
import subprocess, time
from common import until
from drv import wait_port
SANDBOX = r"C:\Program Files\Sandboxie-Plus\Start.exe"
subprocess.Popen([SANDBOX, "/box:Steam2", r"D:\coop-test\dinao\B\DinaoQA-B.exe", "-screen-fullscreen", "0",
                  "-screen-width", "1280", "-screen-height", "720", "-monitor", "2"])
a, b = wait_port(47811, 60), wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "MainMenu", 150, "main menu")
time.sleep(5)
code = a.cmd("coopui mycode").get("result")
print("B join:", b.cmd(f"coopui join {code}").get("result"))
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in game", every=3)
time.sleep(3)
print("A:", a.cmd("coopui state").get("result"), "| B:", b.cmd("coopui state").get("result"))
for d in (a, b):
    d.cmd("virtual real")  # hand input to the real mouse/keyboard for the human player
