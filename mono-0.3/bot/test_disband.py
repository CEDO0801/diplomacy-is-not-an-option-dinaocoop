"""#19: the guest dismisses selected soldiers; they must become citizens on both sides."""
import time
from start_pair import start
from place import pos
a, b = start()
def units(d, o): return [i for i in d.cmd("find UnitSizeBase 400")["ids"].split() if f"value={o};" in d.cmd(f"get {i} ObjectId").get("value", "")]
b.cmd("cmd CameraTownHallFocusCommand late"); time.sleep(2)
us = units(b, 66) + units(b, 68)
scr = [b.cmd(f"toscreen {pos(b, u)[0]} 0 {pos(b, u)[1]}") for u in us]
xs, ys = [s["x"] for s in scr], [s["y"] for s in scr]
print("soldiers", len(us), "screen", min(xs), max(xs), min(ys), max(ys))
b.drag(0, int(min(xs) - 25), int(min(ys) - 20), int(max(xs) + 25), int(max(ys) + 40), steps=10); time.sleep(1.2)
sel = b.cmd("find Selected 50")["ids"].split(); print("selected", len(sel))
n0 = len(units(a, 66) + units(a, 68)); b.cmd("cmd UnitDisbandCommand late"); time.sleep(6)
n1, g1 = len(units(a, 66) + units(a, 68)), len(units(b, 66) + units(b, 68))
print("host", n0, "->", n1, "guest", g1)
print("PASS" if sel and n1 < n0 and g1 == n1 else "FAIL")
