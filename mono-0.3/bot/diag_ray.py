import time
from drv import wait_port
from place import pos
a, b = wait_port(47811, 20), wait_port(47812, 20)
a.cmd("souls 5000"); b.cmd("mouse 600 350"); time.sleep(.3); b.cmd("cmd SpellTypeChangeCommand param 6 late"); time.sleep(1.5)
b.cmd("cmd SpellCastCommand late"); time.sleep(1.6); b.cmd("mouse 640 360"); time.sleep(.6)
EFF = "304 149 148 151 153 156 155 372 371 374 598094009 1006598454"
print("host", a.cmd("objcount " + EFF)["list"]); print("guest", b.cmd("objcount " + EFF)["list"])
a.cmd("shot D:/coop-test/dinao/logs/ray_host.png"); b.cmd("shot D:/coop-test/dinao/logs/ray_guest.png"); time.sleep(1.5)
