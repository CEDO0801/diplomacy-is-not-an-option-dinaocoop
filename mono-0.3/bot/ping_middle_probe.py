"""0.3.3: short middle click pings (both sides); middle hold and middle drag do not ping, the drag still moves the camera;
Alt + left click still pings. A host, B guest (tcp)."""
import time, sys
from start_pair import start
a, b = start(sys.argv[1] if len(sys.argv) > 1 else "test 1")
res = {}
A, B = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log", "D:/coop-test/dinao/B/BepInEx/dinao_coop.log"
def log(p, s): return [l.strip()[19:] for l in open(p, encoding="utf-8", errors="replace") if s in l]
def got(lg, n): time.sleep(.9); return log(lg, "ping received")[n:]

for who, o, lg in (("guest", b, A), ("host", a, B)):
    # short middle click
    n = len(log(lg, "ping received")); o.click(2, 640, 330); g = got(lg, n)
    print(who, "middle click:", g); res[f"middle click {who}"] = len(g) == 1
    time.sleep(.4)
    # held 0.8 s without moving: no ping
    n = len(log(lg, "ping received")); o.click(2, 600, 330, hold=0.8); g = got(lg, n)
    print(who, "middle hold:", g); res[f"no ping on hold {who}"] = len(g) == 0
    time.sleep(.4)
    # drag 120 px within 0.2 s: no ping, the camera moves or turns (game: middle button = camera control)
    c0 = (o.cmd("camat"), o.cmd("camrot")); n = len(log(lg, "ping received"))
    o.cmd("mouse 640 360"); time.sleep(.08); o.cmd("down 2")
    for k in range(1, 7): o.cmd(f"mouse {640 - 20 * k} 360"); time.sleep(.03)
    o.cmd("up 2"); g = got(lg, n); c1 = (o.cmd("camat"), o.cmd("camrot"))
    print(who, "middle drag:", g, "camera", c0, "->", c1); res[f"no ping on drag {who}"] = len(g) == 0
    res[f"drag moves camera {who}"] = c0 != c1
    time.sleep(.4)
    # Alt + left click still works
    n = len(log(lg, "ping received"))
    o.cmd("mouse 640 330"); time.sleep(.3); o.cmd("keydown LeftAlt"); time.sleep(.2); o.click(0, 640, 330); time.sleep(.3); o.cmd("keyup LeftAlt")
    g = got(lg, n); print(who, "alt click:", g); res[f"alt click {who}"] = len(g) == 1
    time.sleep(.4)

errs = [l for p in (A, B) for l in log(p, "ERROR")]; print("errors", len(errs), errs[:3])
print(res); print("PASS" if all(res.values()) and not errs else "FAIL")
