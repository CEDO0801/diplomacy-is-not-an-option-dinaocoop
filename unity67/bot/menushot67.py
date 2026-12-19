"""z15b smoke (2026-12-18): copy A-rel alone, role Off. In-game screenshots (ScreenCapture, never the desktop) of the
main menu with the CO-OP button and of the opened co-op page, plus the drawn-label list. Test copy only (port 47811)."""
import time
from drv import wait_port
from pair67 import call

d = wait_port(47811, 300)
end = time.time() + 240
while time.time() < end:
    s = call(d, "status")
    if s.get("scene") == "MainMenu" and not s.get("loading"):
        break
    time.sleep(2)
print("status", {k: s.get(k) for k in ("scene", "loading")}, flush=True)
time.sleep(5)
print("shot main", call(d, "shot rel-menu-main"), flush=True)
print("drawn main", call(d, "uimenu").get("drawn", ""), flush=True)
call(d, "coopui press CO-OP")
time.sleep(2)
m = call(d, "uimenu")
print("page", m.get("page"), "drawn", m.get("drawn", ""), flush=True)
print("shot page", call(d, "shot rel-menu-page"), flush=True)
call(d, "coopui press ZURÜCK")
time.sleep(1)
print("page after back", call(d, "uimenu").get("page"), flush=True)
