"""debug: co-op page Esc via the mod's virtual key (solo, copy A, main menu)"""
import time
from drv import wait_port
from pair67 import call
d = wait_port(47811, 300)
for _ in range(120):
    s = call(d, "status")
    if s.get("scene") == "MainMenu" and not s.get("loading"):
        break
    time.sleep(2)
time.sleep(4)
print("press", call(d, "coopui press CO-OP"))
time.sleep(1.5)
print("menu", {k: v for k, v in call(d, "uimenu").items() if k in ("page", "state")})
print("vin on", call(d, "vin on"))
print("key", call(d, "vin key down Escape"))
for i in range(10):
    time.sleep(0.3)
    m = call(d, "uimenu")
    print(i, m.get("page"), m.get("state"))
print("key up", call(d, "vin key up Escape"), call(d, "vin off"))
