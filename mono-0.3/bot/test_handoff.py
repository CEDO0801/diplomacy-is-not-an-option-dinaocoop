"""Playtest 0.3.7 #21 (E): a unit the guest selects is deselected on the host (and the other way round), and the
host's next move order no longer takes it back. Also #20 (D): guest building -> host log shows the construction
overlay held back; #14 (C): F10 list next to the resource bar (log line + in-game shot). A host, B guest."""
import time
from start_pair import start
from common import parse_units, guest_log

W, H = 1280, 720
A = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"
a, b = start()
fails = []
def check(name, cond):
    print(("ok   " if cond else "FAIL ") + name)
    if not cond: fails.append(name)
def sel(d): return d.cmd("selids").get("ids", "").split()
def log(p, s): return [l.strip()[19:200] for l in open(p, encoding="utf-8", errors="replace") if s in l]
def box(d, pts):
    xs = [p[0] for p in pts]; ys = [p[1] for p in pts]
    d.drag(0, max(5, min(xs) - 25), max(5, min(ys) - 25), min(W - 5, max(xs) + 25), min(H - 5, max(ys) + 25))
    time.sleep(0.4); d.cmd("virtual off")
time.sleep(3)

# --- E: host selects visible units, guest selects the same group in its own screen
ua = [u for u in parse_units(a.cmd("units 500")) if 40 < u[4] < W - 40 and 100 < u[5] < H - 100]
ub = [u for u in parse_units(b.cmd("units 500")) if 40 < u[4] < W - 40 and 100 < u[5] < H - 100]
print("visible units host", len(ua), "guest", len(ub))
box(a, [(u[4], u[5]) for u in ua]); time.sleep(1.5)
h0 = sel(a); print("host selected", len(h0))
box(b, [(u[4], u[5]) for u in ub]); time.sleep(2)
g1, h1 = sel(b), sel(a)
overlap = set(g1) & set(h1)
print(f"guest selected {len(g1)}, host now {len(h1)}, overlap {len(overlap)}")
check("guest selected some of the host's units", len(set(g1) & set(h0)) > 0)
check("host let go of the guest's units", len(overlap) == 0)
# host gives a move order: none of the guest's units may come along (host selection after the order)
a.click(1, 150, H // 2); a.cmd("virtual off"); time.sleep(2)
h2 = sel(a)
check("after host order: guest's units still not in host selection", not (set(g1) & set(h2)))
# the other way: host reselects everything -> guest lets go
box(a, [(u[4], u[5]) for u in ua]); time.sleep(2)
g3, h3 = sel(b), sel(a)
print(f"host reselected {len(h3)}, guest now {len(g3)}")
check("guest let go after host reselected", not (set(g3) & set(h3)))

# --- D: guest places a house; host log must show the overlay held back
before = len(log(A, "construction overlay held back"))
for sx, sy in [(620, 350), (680, 350), (620, 300), (560, 350)]:
    b.cmd("cmd ConstructionSelectCommand param 91"); time.sleep(0.6)
    b.cmd(f"mouse {sx} {sy}"); time.sleep(0.4)
    b.click(0, sx, sy); time.sleep(1.5); b.click(1, sx, sy); time.sleep(1.5)
    if len(log(A, "construction overlay held back")) > before: break
b.cmd("virtual off"); time.sleep(2)
od = log(A, "construction overlay held back")
print("overlay lines:", od[-2:])
check("host held the construction overlay back during a guest building", len(od) > before)

# --- C: F10 list next to the resource bar
for d in (a, b):
    d.cmd("keydown F10"); time.sleep(.25); d.cmd("keyup F10"); time.sleep(.4)
time.sleep(1.5)
a.cmd("shot D:/coop-test/dinao/logs/f10_host.png"); b.cmd("shot D:/coop-test/dinao/logs/f10_guest.png")
bar = log(A, "resource bar ends at") + log(guest_log(), "resource bar ends at")
print("bar lines:", bar[-2:]); print("sync host:", a.cmd("netlist").get("sync"))
check("F10 list found the resource bar", len(bar) > 0)

errs = [l.strip()[:160] for p in (A, guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
print("selection lines host:", log(A, "selection:")[-3:]); print("guest:", log(guest_log(), "selection:")[-3:])
print("errors:", len(errs), errs[:2])
print("PASS" if not fails and not errs else f"FAIL {fails}")
