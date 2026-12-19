"""Theory: the guest crashes when its ray-obstacle count crosses a power of two (cache resize). The host
instantiates buildings of type OBJ until the count passes LIMIT; print counts and guest state."""
import sys, os, time
from start_pair import start
obj = "95"; QUERY = sys.argv[1] if len(sys.argv) > 1 else "status"
a, b = start()
pid = a.cmd(f"prefabs {obj}")["prefabs"].split()[0].split("(")[0]
for i in range(60):
    ca, cb = a.cmd("obstacles")["count"], (b.cmd(QUERY) and 0)
    print(i, "obstacles host", ca, "guest", cb, flush=True)
    if i >= 2: break
    x, z = 40 + (i % 6) * 20, 130 + (i // 6) * 20
    a.cmd(f"spawn {pid} {x} 0 {z}"); time.sleep(2)
    try: b.cmd("status")
    except Exception: print("GUEST DIED after", i + 1, "spawns"); break
