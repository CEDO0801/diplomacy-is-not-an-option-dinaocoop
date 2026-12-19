"""Formation circles (#12): the guest box-selects units and right-clicks; its own screen must show the formation
view (FormationViewPriority entities placed with a scale) like the host, and units must stay in sync afterwards."""
import time
from start_pair import start
from common import parse_units, guest_log
from sync_check import check
W, H = 1280, 720
a, b = start()
def shown(d):
    ids = d.cmd("find FormationViewPriority 300")["ids"].split()
    return sum(1 for i in ids if "float3(0f, 0f, 0f)" not in d.cmd(f"get {i} NonUniformScale").get("value", "float3(0f, 0f, 0f)"))
def drag_shown(d, x0, y0):
    # hold the right button and drag: the formation circles show while dragging (on the host's game logic)
    d.cmd(f"mouse {x0} {y0}"); time.sleep(0.2); d.cmd("down 1")
    for x in range(x0, x0 + 100, 10): d.cmd(f"mouse {x} {y0 + 10}"); time.sleep(0.05)
    time.sleep(0.4)
    r = (shown(a), shown(b))
    d.cmd(f"shot D:/coop-test/dinao/logs/formation_{'guest' if d is b else 'host'}_drag_on_guest.png") if d is b else b.cmd("shot D:/coop-test/dinao/logs/formation_host_drag_on_guest.png")
    d.cmd("up 1"); time.sleep(0.5); d.cmd("virtual off")
    return r
units = parse_units(b.cmd("units 500"))
vis = [(u[4], u[5]) for u in units if 40 < u[4] < W - 40 and 120 < u[5] < H - 120]
cx = sum(x for x, _ in vis) / len(vis); cy = sum(y for _, y in vis) / len(vis)
b.drag(0, max(10, cx - 160), max(10, cy - 110), min(W - 10, cx + 160), min(H - 10, cy + 110)); time.sleep(0.5)
n = len(b.cmd("selids").get("ids", "").split()); print("guest selected", n)
g = drag_shown(b, 560, 360)
print("guest drags: circles shown host", g[0], "guest", g[1])
time.sleep(3)
units = parse_units(a.cmd("units 500"))
vis = [(u[4], u[5]) for u in units if 40 < u[4] < W - 40 and 120 < u[5] < H - 120]
hx = sum(x for x, _ in vis) / len(vis); hy = sum(y for _, y in vis) / len(vis)
a.drag(0, max(10, hx - 160), max(10, hy - 110), min(W - 10, hx + 160), min(H - 10, hy + 110)); time.sleep(0.5)
print("host selected", len(a.cmd("selids").get("ids", "").split()))
h = drag_shown(a, 600, 420) if a.cmd("selids").get("ids") else (0, 0)
print("host drags: circles shown host", h[0], "guest", h[1])
best = (min(g[0], h[0]), min(g[1], h[1]))
b.cmd("virtual off"); time.sleep(6)
good, line, _ = check(a, b, "after move")
print(line)
errs = [l.strip()[:160] for p in ("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
print("errors:", len(errs), errs[:2])
print("PASS" if n and best[1] > 0 and good and not errs else "FAIL")
