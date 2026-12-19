"""Graves (#16): the host builds a cemetery (78) and a gravediggers' hut (95), citizens die, gravediggers bury them.
The guest must show the same tombstone count at the cemetery and lose the Corpses alert when the host does.
Local TCP, A = host, B = guest."""
import time
from start_pair import start
from place import place, pos
from common import visual_diff, guest_log
a, b = start()
cem = place(a, a, obj=78); dig = place(a, a, obj=95, spots=((620, 350), (680, 350), (620, 300), (560, 350), (700, 420), (540, 420), (500, 300), (760, 300), (450, 450), (800, 450), (400, 350), (850, 350)))
print("cemetery", cem, "gravediggers", dig)
if not cem or not dig: raise SystemExit("FAIL: could not place")
cx, cz = pos(a, cem)
a.cmd("timecmd 5"); time.sleep(40)  # both built
def built(d, e): return "InConstruction" not in d.cmd(f"comps {e}").get("comps", "")
print("built", built(a, cem), built(a, dig))
cits = a.cmd("find Citizen 12")["ids"].split()[4:12]
for c in cits: a.cmd(f"set {c} Health currentHealth 0")
print("killed", len(cits))
CEMS = [pos(a, i) for i in a.cmd("find BuildingBase 3000")["ids"].split() if "value=78;" in a.cmd(f"get {i} ObjectId").get("value", "")]
def tomb(d):
    # tombstone models are picked at random from 4 variants: compare the total per cemetery
    return tuple(sum(v for k, v in __import__("common").visuals(d, x, z, 14)[0].items() if k.endswith("|tombstone")) for x, z in CEMS)
seen_alert, ok = False, True
T0 = sum(tomb(a)); print("tombstones before", tomb(a), tomb(b))
for i in range(30):
    time.sleep(4)
    aa, ab = a.cmd("alerts")["alerts"], b.cmd("alerts")["alerts"]
    ta, tb = tomb(a), tomb(b)
    st_a = ""
    print(f"t+{4*i+4}s host alerts [{aa}] tombs {ta} | guest [{ab}] tombs {tb} | {st_a}")
    if sum(ta) > T0 and ta == tb and aa == ab and "Corpses" not in aa: break
a.cmd("timecmd 3")
ok = aa == ab and ta == tb and sum(ta) > T0
errs = [l.strip()[:160] for p in ("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
print("errors:", len(errs), errs[:2]); print("PASS" if ok and not errs else "FAIL")
