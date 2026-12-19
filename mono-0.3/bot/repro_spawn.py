"""Count theory: the host instantiates N houses (prefab 91) on a grid; the guest mirror spawns each. Guest alive?"""
import sys, time
from start_pair import start
a, b = start()
pf = a.cmd("prefabs 91")
print(str(pf)[:200])
pid = pf["prefabs"].split()[0].split("(")[0]
print("prefab", pid)
n = int(sys.argv[1]) if len(sys.argv) > 1 else 16
for i in range(n):
    x, z = 60 + (i % 4) * 15, 120 + (i // 4) * 15
    r = a.cmd(f"spawn {pid} {x} 0 {z}"); time.sleep(2.5)
    try: alive = b.cmd("status").get("scene")
    except Exception as e: print(i + 1, "GUEST DIED"); break
    print(i + 1, r.get("entity"), "guest", alive, flush=True)
