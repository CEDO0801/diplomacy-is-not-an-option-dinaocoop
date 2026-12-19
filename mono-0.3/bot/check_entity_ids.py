"""Load the same save in A and B (without pressing continue, so time does not run) and compare unit entity ids."""
import sys
import threading

from common import boot, parse_units

SAVE = sys.argv[1] if len(sys.argv) > 1 else "test 1"
res = {}


def run(name, port):
    d = boot(port, SAVE, press_continue=False)
    import time
    time.sleep(8)  # loading screen: world exists, time stopped
    res[name] = (d, parse_units(d.cmd("units 100000")), d.cmd("status"))


threads = [threading.Thread(target=run, args=a) for a in (("A", 47811), ("B", 47812))]
for t in threads:
    t.start()
for t in threads:
    t.join()

ua, ub = res["A"][1], res["B"][1]
print("A:", len(ua), res["A"][2].get("timeScale"), "B:", len(ub), res["B"][2].get("timeScale"))
ka = {(u[0], u[1]): (u[2], u[3]) for u in ua}
kb = {(u[0], u[1]): (u[2], u[3]) for u in ub}
same_id = set(ka) & set(kb)
same_pos = sum(1 for k in same_id if abs(ka[k][0] - kb[k][0]) < 0.01 and abs(ka[k][1] - kb[k][1]) < 0.01)
print(f"ids in both: {len(same_id)}, of those at the same position: {same_pos}")
print("A first:", ua[:4])
print("B first:", ub[:4])
