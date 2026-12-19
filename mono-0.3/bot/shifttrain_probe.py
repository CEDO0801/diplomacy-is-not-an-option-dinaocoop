"""Playtest 0.3.0 #19: Shift+click in the barracks trains 5 on the host; what does the guest get? The guest builds a
barracks (113) on "test 1", the host finishes it. Stock high (CurrentX singletons). 1) host: select + Shift ->
how many the panel offers (trainstate 66). 2) guest the same. 3) guest Shift-trains for real: host queue. 4) again
(queue cap). Argument: food stock (default 3000; small = only some affordable). A host, B guest. logs/shifttrain.jsonl"""
import json, subprocess, sys, time
from common import boot, until, guest_log
from drv import wait_port
from place import pos
HOSTLOG = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"
OUT = "D:/coop-test/dinao/logs/shifttrain.jsonl"
FOOD = int(sys.argv[1]) if len(sys.argv) > 1 else 3000
def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = boot(47811, "test 1"); b = wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in game", every=3)
time.sleep(8)
def stock(n_food, n=3000):
    for t, v in (("CurrentFood", n_food), ("CurrentWood", n), ("CurrentStone", n), ("CurrentIron", n)):
        for i in a.cmd(f"find {t} 3").get("ids", "").split(): a.cmd(f"set {i} {t} valueContainer.value {v}")
stock(3000)
def ids(d): return set(d.cmd("find Barraks 10")["ids"].split())
def trainers(d): return set(d.cmd("find UnitTrainingProcess 30").get("ids", "").split())
ta0, tb0 = trainers(a), trainers(b)
ba, bb = ids(a), ids(b)
for sx, sy in [(620, 350), (680, 350), (620, 300), (560, 350), (700, 420), (540, 420), (760, 330), (480, 330)]:
    b.cmd("cmd ConstructionSelectCommand param 113"); time.sleep(0.6)
    b.cmd(f"mouse {sx} {sy}"); time.sleep(0.4); b.click(0, sx, sy); time.sleep(1.5); b.click(1, sx, sy); time.sleep(1.5)
    if ids(a) - ba: break
b.cmd("virtual off"); time.sleep(2)
na, nb = list(ids(a) - ba), list(ids(b) - bb)
if not na or not nb: raise SystemExit("FAIL: barracks not placed")
ha, hb = na[0], nb[0]
a.cmd("timecmd 5")
for _ in range(120):
    time.sleep(2)
    if "InConstruction" not in a.cmd(f"comps {ha}")["comps"]: break
a.cmd("timecmd 1"); time.sleep(3)
# the finished barracks may be a new entity: take the new trainer on each side
nta, ntb = list(trainers(a) - ta0), list(trainers(b) - tb0)
print("trainers new", nta, ntb)
if nta and ntb: ha, hb = nta[0], ntb[0]
stock(FOOD)
time.sleep(2)
def offer(d, e):
    for i in d.cmd("find Selected 100").get("ids", "").split(): d.cmd(f"tag {i} - Selected")
    d.cmd("keydown LeftShift"); time.sleep(0.3)
    d.cmd(f"tag {e} + Selected"); time.sleep(0.5)
    x, z = pos(d, e); p = d.cmd(f"toscreen {x} 2 {z}")
    d.click(0, int(p["x"]), int(p["y"])); time.sleep(1.2)  # a real click: the panel state is made on selection
    st = d.cmd("trainstate 66")["state"]
    d.cmd("keyup LeftShift"); d.cmd("virtual off")
    n = int(st.split("buyCount=")[1].split()[0]) if "buyCount=" in st else -1
    return n, st[st.find("| 66"):][:220]
r = {"food": FOOD}
r["host offers"], r["host state"] = offer(a, ha)
for i in a.cmd("find Selected 100").get("ids", "").split(): a.cmd(f"tag {i} - Selected")
r["guest offers"], r["guest state"] = offer(b, hb)
def q(): return [a.cmd(f"queue {ha}").get("count", -1), b.cmd(f"queue {hb}").get("count", -1)]
r["queue before"] = q()
for i in b.cmd("find Selected 100").get("ids", "").split(): b.cmd(f"tag {i} - Selected")
b.cmd(f"tag {hb} + Selected"); time.sleep(0.5)
b.cmd("keydown LeftShift"); time.sleep(.4); b.cmd("cmd UnitTrainCommand param 66 late"); time.sleep(1.5); b.cmd("keyup LeftShift"); time.sleep(1.5)
r["queue after guest shift"] = q()
r["guest offers now"] = offer(b, hb)[0]
for i in b.cmd("find Selected 100").get("ids", "").split(): b.cmd(f"tag {i} - Selected")
b.cmd(f"tag {hb} + Selected"); time.sleep(0.5)
b.cmd("keydown LeftShift"); time.sleep(.4); b.cmd("cmd UnitTrainCommand param 66 late"); time.sleep(1.5); b.cmd("keyup LeftShift"); time.sleep(1.5)
r["queue after 2nd"] = q()
for i in b.cmd("find Selected 100").get("ids", "").split(): b.cmd(f"tag {i} - Selected")
added = r["queue after guest shift"][0] - r["queue before"][0]
checks = {"guest trains what the host would offer": added == r["host offers"], "guest panel offers the host's count": r["guest offers"] == r["host offers"],
          "guest queue shows the host's": r["queue after guest shift"][0] == r["queue after guest shift"][1]}
hl = [l.strip()[19:220] for l in open(HOSTLOG, encoding="utf-8", errors="replace") if "UnitTrain" in l or "ERROR" in l]
ok = all(checks.values())
with open(OUT, "a", encoding="utf-8") as f: f.write(json.dumps(dict(checks=checks, r=r, A=hl[-3:], ok=ok)) + "\n")
print(json.dumps(checks)); print(json.dumps(r)); print("A:", hl[-2:]); print("PASS" if ok else "FAIL")
