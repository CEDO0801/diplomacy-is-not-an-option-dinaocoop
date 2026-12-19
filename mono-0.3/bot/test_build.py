"""Co-op construction test: the GUEST places a house (type 91) with its mouse; the host must build it and the guest
must show it (mirror). A = host, B = guest, both on the main menu. Short output."""
import threading
import time

from common import boot, guest_log

drivers = {}
ts = [threading.Thread(target=lambda n, p: drivers.__setitem__(n, boot(p, "test 1")), args=x) for x in (("A", 47811), ("B", 47812))]
for t in ts:
    t.start()
for t in ts:
    t.join()
a, b = drivers["A"], drivers["B"]
time.sleep(4)


def count(d):
    return d.cmd("find BuildingBase 3000")["count"]


before = (count(a), count(b))
spots = [(620, 350), (680, 350), (620, 300), (560, 350)]
for sx, sy in spots:
    b.cmd("cmd ConstructionSelectCommand param 91")
    time.sleep(0.6)
    b.cmd(f"mouse {sx} {sy}")
    time.sleep(0.4)
    b.click(0, sx, sy)
    time.sleep(1.5)
    b.click(1, sx, sy)
    time.sleep(1.5)
    if count(a) > before[0]:
        break
b.cmd("virtual off")
time.sleep(2)
after = (count(a), count(b))
print("BuildingBase host/guest before", before, "after", after)
for side, path in (("guest", guest_log()), ("host", "D:/coop-test/dinao/A/BepInEx/dinao_coop.log")):
    lines = [l.strip()[19:200] for l in open(path, encoding="utf-8", errors="replace") if "build" in l.lower() or "mirror spawned" in l or "ERROR" in l]
    print(side, "|", " || ".join(lines[-4:]))
print("PASS" if after[0] == before[0] + 1 and after[1] == before[1] + 1 else "FAIL")
