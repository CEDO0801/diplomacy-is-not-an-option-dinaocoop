"""0.3.4: top-right list. F10: off -> short list -> details -> off. Short list: both players, delay in ms (B holds its
answers 300 ms back: A shows about 300 ms and "langsam", B stays small). Details: minute avg/max, spikes, drops,
KB/s, who did what (own clicks counted, the host's replays of guest commands not), sync line. A host, B guest (tcp)."""
import time, sys
from start_pair import start
a, b = start(sys.argv[1] if len(sys.argv) > 1 else "test 1")
res = {}
A, B = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log", "D:/coop-test/dinao/B/BepInEx/dinao_coop.log"
def nl(d):
    r = d.cmd("netlist")
    for k in ("rtt", "up", "down"): r[k] = float(r[k])
    for k in ("mode", "spikes", "drops"): r[k] = int(r[k])
    return r
def log(p, s): return [l.strip()[19:] for l in open(p, encoding="utf-8", errors="replace") if s in l]
def tap(d, k="F10"): d.cmd(f"keydown {k}"); time.sleep(.25); d.cmd(f"keyup {k}"); time.sleep(.4)
def acts(d): return [int(x) for x in nl(d)["mine"].split(",")]
def theirs(d): return [int(x) for x in nl(d)["theirs"].split(",")]

time.sleep(4)
res["off at start"] = nl(a)["mode"] == 0 and nl(b)["mode"] == 0
tap(a); tap(b)
res["F10 1x short"] = nl(a)["mode"] == 1 and nl(b)["mode"] == 1
na, nb = nl(a), nl(b); print("normal host", na["text"], "guest", nb["text"])
res["normal ms"] = 0 <= na["rtt"] < 120 and 0 <= nb["rtt"] < 120
tap(a); tap(b)
res["F10 2x details"] = nl(a)["mode"] == 2 and nl(b)["mode"] == 2
time.sleep(3)
na, nb = nl(a), nl(b)
print("host details:", na["details"], "|", na["sync"]); print("guest details:", nb["details"], "|", nb["sync"])
res["data flows"] = na["up"] > 0 and na["down"] > 0 and nb["up"] > 0 and nb["down"] > 0
res["minute shown"] = "Schnitt" in na["details"] and "Schnitt" in nb["details"]
res["no drops"] = na["drops"] == 0 and nb["drops"] == 0
res["sync good"] = na["sync"].startswith("Sync: gleich") and nb["sync"].startswith("Sync: gleich") and " s hinter" not in na["sync"] + nb["sync"]  # 0.3.8: "(Gast 41 ms hinter dem Host)" follows

# who did what: the guest clicks first; the host's replays of them must not count for the host
m0a, m0b = acts(a), acts(b); print("start counts host", m0a, "guest", m0b)
b.cmd("cmd UnitTrainCommand param 66 late"); time.sleep(1.5)
b.cmd("cmd UnitTrainCommand param 66 late"); time.sleep(1.5)
b.cmd("cmd SpellCastCommand late"); time.sleep(1.5)
b.click(2, 640, 330); time.sleep(1.5)
time.sleep(2.5)
ga, gb = acts(a), acts(b); print("after guest: host", ga, "guest", gb, "host sees guest", theirs(a))
res["guest counted"] = [gb[i] - m0b[i] for i in range(4)] == [0, 2, 1, 1]
res["host not counted for guest"] = ga == m0a
res["host sees guest counts"] = theirs(a) == gb
a.cmd("cmd UnitTrainCommand param 66 late"); time.sleep(1.5)
a.cmd("cmd SpellCastCommand late"); time.sleep(1.5)
a.click(2, 640, 330); time.sleep(4)
ha, hb = acts(a), acts(b); print("after host: host", ha, "guest", hb, "guest sees host", theirs(b))
res["host counted"] = [ha[i] - ga[i] for i in range(4)] == [0, 1, 1, 1]
res["guest unchanged by host"] = hb == gb
res["guest sees host counts"] = theirs(b) == ha
# a real build click on each side (barracks 113); the host builds the guest's one by a replay, which must not count
for st, v in (("FoodStorage", 300), ("WoodStorage", 900), ("StoneStorage", 900)):
    i = a.cmd(f"find {st} 1")["ids"]
    if i: a.cmd(f"set {i} {st} stored {v}")
time.sleep(2)
def build(d, other):
    c0, o0 = acts(d)[0], acts(other)[0]
    for sx, sy in [(620, 350), (680, 350), (620, 300), (560, 350), (700, 420), (540, 420), (760, 330), (480, 330)]:
        d.cmd("cmd ConstructionSelectCommand param 113"); time.sleep(0.6)
        d.cmd(f"mouse {sx} {sy}"); time.sleep(0.4)
        d.click(0, sx, sy); time.sleep(1.5); d.click(1, sx, sy); time.sleep(1.5)
        if acts(d)[0] > c0: break
    d.cmd("virtual off"); time.sleep(3)
    return acts(d)[0] - c0, acts(other)[0] - o0
gb_, ob_ = build(b, a); print("guest build: guest +", gb_, "host +", ob_, "host log", log(A, "applied guest build")[-1:] or log(A, "guest build")[-1:])
res["guest build counted once"] = gb_ == 1 and ob_ == 0
hb_, ob2 = build(a, b); print("host build: host +", hb_, "guest +", ob2)
res["host build counted once"] = hb_ == 1 and ob2 == 0
time.sleep(2); res["build counts exchanged"] = theirs(a) == acts(b) and theirs(b) == acts(a)
print("modes", nl(a)["mode"], nl(b)["mode"])
a.cmd("shot D:/coop-test/dinao/logs/netlist_details_host.png"); b.cmd("shot D:/coop-test/dinao/logs/netlist_details_guest.png"); time.sleep(1)

# slow line: spike counted, ms "langsam"
b.cmd("netlist delay 300"); time.sleep(9)
na, nb = nl(a), nl(b); print("slow: host", na["text"], na["details"], "| guest", nb["text"])
res["slow shown on host"] = 280 <= na["rtt"] < 420 and "langsam" in na["text"]
res["spike counted"] = na["spikes"] >= 1 and "höchste" in na["details"]
res["guest unaffected"] = nb["rtt"] < 120
b.cmd("netlist delay 0"); time.sleep(9)
na = nl(a); print("back to normal host", na["text"]); res["recovers"] = na["rtt"] < 120

tap(a); res["F10 3x off"] = nl(a)["mode"] == 0 and nl(b)["mode"] == 2
tap(a); res["F10 again short"] = nl(a)["mode"] == 1

errs = [l for p in (A, B) for l in log(p, "ERROR")]; print("errors", len(errs), errs[:3])
print("host log", log(A, "rtt ")[-1:])
print("guest log", log(B, "rtt ")[-1:])
bad = [k for k, v in res.items() if not v]
print(f"{len(res) - len(bad)}/{len(res)}", "bad:", bad); print("PASS" if not bad and not errs else "FAIL")
