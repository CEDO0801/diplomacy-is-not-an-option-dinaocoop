"""Place obj at the screen spot whose ground point is nearest to (gx, gz) (guest flow). Usage: repro_spot.py obj gx gz"""
import sys, time
from start_pair import start
from place import place, pos
items = [(int(t.split("@")[0]), float(t.split("@")[1].split(",")[0]), float(t.split("@")[1].split(",")[1])) for t in sys.argv[1:]]
a, b = start()
for st in ("WoodStorage", "StoneStorage", "IronStorage", "FoodStorage", "MoneyStorage", "GoldStorage"):
    for i in a.cmd(f"find {st} 20").get("ids", "").split():
        a.cmd(f"set {i} {st} stored 5000")
best = None
for y in range(200, 520, 10):
    for x in range(380, 1000, 10):
        pass
def ground(sx, sy):
    b.cmd(f"mouse {sx} {sy}"); time.sleep(0.05)
    g = b.cmd("status")["input"]; v = g.split("ground=float2(")[1].split(")")[0].replace("f", "").split(", ")
    return float(v[0]), float(v[1])
grid = []
for sy in range(200, 540, 20):
    for sx in range(360, 1020, 20):
        grid.append((sx, sy) + ground(sx, sy))
for obj, gx, gz in items:
    sx, sy, x, z = min(grid, key=lambda c: (c[2] - gx) ** 2 + (c[3] - gz) ** 2)
    h = place(a, b, obj=obj, spots=((sx, sy),))
    print(obj, "at", round(x, 1), round(z, 1), "->", h, pos(a, h) if h else "", flush=True)
    try: b.cmd("status")
    except Exception as e: print("GUEST DIED"); break
time.sleep(8)
try: print("guest alive:", b.cmd("status").get("scene"))
except Exception as e: print("GUEST DIED", e)
