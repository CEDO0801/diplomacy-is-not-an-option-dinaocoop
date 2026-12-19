"""0.2.9 playtest #15: "not enough resources" missing on the guest while units are in the queue (with an empty queue it
came). The warning shows when the clicked train action carries restriction flag 8 (lack of resources) on action 71.
Host and guest select the same barracks; resources go to zero; the guest's flag-8 restrictions must match the host's,
with an empty queue and with a running queue. A host, B guest (tcp). Arg: save (default "sandbox owner")."""
import sys, time
from start_pair import start
from place import pos
save = sys.argv[1] if len(sys.argv) > 1 else "sandbox owner"
a, b = start(save); res = {}
def flags(d):
    r = d.cmd("restr 71").get("r", "")
    f = {x.split("/")[1]: int(x.rsplit("=", 1)[1]) for x in r.split() if "=" in x}
    return f
def lack(f): return sorted(k for k, v in f.items() if v & 8)
a.cmd("res 9000"); time.sleep(2)
if not b.cmd("find Barraks 1").get("ids", ""):  # no barracks in the save: the guest places one, the host finishes it
    from place import place
    h = place(a, b, obj=113); print("barracks placed", h)
    if not h: raise SystemExit("FAIL: barracks not placed")
    a.cmd("timecmd 5")
    for _ in range(90):
        time.sleep(2)
        if "InConstruction" not in a.cmd(f"comps {h}")["comps"]: break
    a.cmd("timecmd 3"); time.sleep(3)
ha = [e for e in a.cmd("find Barraks 5").get("ids", "").split() if "InConstruction" not in a.cmd(f"comps {e}")["comps"]]
if not ha: raise SystemExit("FAIL: no finished barracks")
p = pos(a, ha[0])
hb = next((e for e in b.cmd("find Barraks 5").get("ids", "").split() if all(abs(u - v) < 1 for u, v in zip(pos(b, e), p))), None)
print("barracks host/guest", ha[0], hb)
if not hb: raise SystemExit("FAIL: guest barracks not found")
def sel(on):
    for d, e in ((a, ha[0]), (b, hb)): d.cmd(f"tag {e} {'+' if on else '-'} Selected")
    time.sleep(2)
def phase(name):
    fa, fb = flags(a), flags(b)
    print(f"{name}: host lack {lack(fa)} guest lack {lack(fb)} | host {fa} guest {fb} | guest res {b.cmd('restr 71').get('res', '')[:90]}")
    return fa, fb
sel(True)
fa, fb = phase("rich")
res["rich: no lack on the guest"] = not lack(fb)
unit = next((k for k, v in sorted(fb.items()) if not v & 32), "66")  # a unit this barracks can train
def click(d):  # the guest presses the train button; did the "not enough resources" warning show?
    w0 = d.cmd("warncount"); d.cmd(f"act 71 {unit}"); time.sleep(1.5); w1 = d.cmd("warncount")
    print("  click", unit, "warnings", w0.get("price"), "->", w1.get("price"), w1.get("last"))
    return w1.get("price", 0) > w0.get("price", 0)
a.cmd("res 0"); time.sleep(5)
fa, fb = phase("poor, empty queue")
res["empty queue: guest lack"] = bool(lack(fb))  # the host's own UI is not refreshed by "res", so it is no reference
res["empty queue: guest click warns"] = click(b)
a.cmd("res 9000"); time.sleep(3)
sel(False); sel(True)
for _ in range(3): b.cmd(f"cmd UnitTrainCommand param {unit} late"); time.sleep(1)
time.sleep(2); q = b.cmd(f"get {hb} UnitTrainingProcess").get("value", ""); qn = a.cmd("find InTraining 50").get("count"); print("unit", unit, "in training host", qn, "guest buffer", q[:120])
a.cmd("res 0"); time.sleep(5)
fa, fb = phase("poor, queue running")
res["queue running"] = (qn or 0) > 0
res["queue running: guest lack"] = unit in lack(fb)
res["queue running: guest click warns"] = click(b)
# fast clicks: just enough for one unit; the host pays for the first, the guest's copy of the resources lags behind
def rv(d): return {x.split("=")[0]: int(x.split("=")[1]) for x in d.cmd("restr 71").get("res", "").split() if "=" in x}
a.cmd("res 9000"); time.sleep(3); r0 = rv(a); b.cmd(f"act 71 {unit}"); time.sleep(3); r1 = rv(a)
price = {k: r0[k] - r1[k] for k in r0 if k in r1 and r0[k] > r1[k] and k != "UnemployedCitizens"}
print("price of", unit, price)
a.cmd("res 0"); time.sleep(1)
for k, v in price.items(): print(" set", a.cmd(f"res {v} {k}").get("set"))
time.sleep(4); t0 = a.cmd("find InTraining 80").get("count") or 0; w0 = b.cmd("warncount").get("price", 0)
for _ in range(3): b.cmd(f"act 71 {unit}"); time.sleep(.25)
time.sleep(4); t1 = a.cmd("find InTraining 80").get("count") or 0; w1 = b.cmd("warncount").get("price", 0)
print(f"fast clicks: host trained {t1 - t0} more, guest warnings {w1 - w0}")
if price: res["fast clicks: every refused click warns"] = (w1 - w0) >= 3 - max(0, t1 - t0)
else: print("fast clicks: price not measured, phase is informational only")
sel(False)
print(res); print("PASS" if all(res.values()) else "FAIL")
