"""0.2.6: symbols at join (#12), training spam / shift / last entry (#8), spell circles and death ray (#6). A host, B guest."""
import time, sys, re
from start_pair import start
from place import place, pos
a, b = start()
res = {}
def glog(s): return [l.strip()[19:] for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if s in l]
def hlog(s): return [l.strip()[19:] for l in open("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if s in l]
time.sleep(6)
def icons(d): return sorted(x for x in d.cmd("icons")["list"].split("|") if x)
ia, ib = icons(a), icons(b); print("symbols host", ia, "guest", ib); res["symbols"] = ia == ib
# --- barracks
a.cmd("res 3000"); time.sleep(1)
hb = place(a, b, obj=113, spots=[(x, y) for y in range(200, 520, 45) for x in range(400, 960, 60)])
a.cmd("timecmd 5")
for _ in range(60):
    time.sleep(3)
    if "InConstruction" not in a.cmd(f"comps {hb}").get("comps", ""): break
a.cmd("timecmd 3"); time.sleep(3)
p = pos(a, hb); gb = next(i for i in b.cmd("find UnitTrainer 20")["ids"].split() if [round(x) for x in pos(b, i)] == [round(x) for x in p])
b.cmd(f"tag {gb} + Selected"); time.sleep(1)
def q(): return a.cmd(f"queue {hb}").get("count", 0), b.cmd(f"queue {gb}").get("count", 0)
t0 = time.time()
for _ in range(8): b.cmd("cmd UnitTrainCommand param 66 late"); time.sleep(0.05)
while q()[0] < 6 and time.time() - t0 < 5: time.sleep(0.03)
th = time.time() - t0
while q()[1] < 6 and time.time() - t0 < 6: time.sleep(0.03)
print(f"8 fast train commands: host had 6+ after {th:.2f} s, guest saw it after {time.time() - t0:.2f} s", q())
for _ in range(12): b.cmd("cmd UnitTrainCancelCommand param 0 late"); time.sleep(0.25)
time.sleep(2); qq = q(); print("after cancelling all", qq, str(b.cmd("trainstate"))[:150]); res["queue empties"] = qq[0] == 0 and qq[1] == 0
b.cmd("keydown LeftShift"); time.sleep(.4); b.cmd("cmd UnitTrainCommand param 66 late"); time.sleep(1.2); b.cmd("keyup LeftShift"); time.sleep(1)
print("shift train", q(), [l[:150] for l in glog('"shift":true')][-1:]); res["shift 5"] = q()[0] == 5
for _ in range(8): b.cmd("cmd UnitTrainCancelCommand param 0 late"); time.sleep(0.25)
b.cmd(f"tag {gb} - Selected")
# --- spells
pid = a.cmd("prefabs 99")["prefabs"].split()[0].split("(")[0]; a.cmd(f"spawn {pid} -80 0 -80"); time.sleep(5); a.cmd("souls 5000"); time.sleep(1)
for ty, n in ((3, "summon"), (2, "heal"), (1, "meteor")):
    b.cmd("mouse 620 350"); time.sleep(.3); b.cmd(f"cmd SpellTypeChangeCommand param {ty} late"); time.sleep(1.5)
    tg = b.cmd("find SpellTarget 5").get("count") or 0
    if ty == 3: a.cmd("shot D:/coop-test/dinao/logs/aim_host.png"); b.cmd("shot D:/coop-test/dinao/logs/aim_guest.png"); time.sleep(1.2)
    b.cmd("cmd SpellCastCommand late"); time.sleep(3.5)
    tg2 = b.cmd("find SpellTarget 5").get("count") or 0
    b.cmd("cmd SpellCancelCommand late"); time.sleep(1.2); tg3 = b.cmd("find SpellTarget 5").get("count") or 0
    print(n, "guest circles before/after cast/after cancel", tg, tg2, tg3); res[n] = (tg, tg2, tg3) == (1, 1, 0)
# --- death ray follows the guest's mouse
b.cmd("mouse 560 340"); time.sleep(.3); b.cmd("cmd SpellTypeChangeCommand param 6 late"); time.sleep(1.5)
print("ray circle guest", b.cmd("find SpellTarget 5").get("count"), [x for x in b.cmd("gs CommonState")["state"].split() if "Spell" in x])
b.cmd("cmd SpellCastCommand late"); tr = []
for k in range(14):
    time.sleep(0.6); b.cmd(f"mouse {560 + k * 10} {340 + (k % 3) * 8}")
    o = a.cmd("rays").get("other", "").split(";")[0].split()
    tr.append(tuple(round(float(x)) for x in o) if o else None)
print("ray on host over time", tr, [l[:120] for l in hlog("guest spell 6")])
alive = [x for x in tr if x]; res["death ray"] = len(alive) >= 3 and len(set(alive)) >= 2
a.cmd("shot D:/coop-test/dinao/logs/ray_host.png"); b.cmd("shot D:/coop-test/dinao/logs/ray_guest.png"); time.sleep(1.5)
time.sleep(6)
for k in range(3):  # both cast in turns: the guest's circle must survive and go away when cancelled
    b.cmd("cmd SpellTypeChangeCommand param 2 late"); time.sleep(1.2); b.cmd("cmd SpellCastCommand late"); time.sleep(2.5)
    a.cmd("cmd SpellTypeChangeCommand param 2 late"); time.sleep(1.0); a.cmd("cmd SpellCastCommand late"); time.sleep(2.0); a.cmd("cmd SpellCancelCommand late"); time.sleep(2)
    n = [("Disabled" in b.cmd(f"comps {i}")["comps"]) for i in (b.cmd("find SpellTarget 5").get("ids") or "").split()]
    b.cmd("cmd SpellCancelCommand late"); time.sleep(1.2); left = b.cmd("find SpellTarget 5").get("count") or 0
    print("turn", k, "guest circles (disabled?)", n, "after cancel", left); res[f"turn{k}"] = n == [False] and left == 0
print([l[:150] for l in glog("spell circles")], [l[:150] for l in hlog("spell circles")], [l[:100] for l in glog("symbols:")][:4])
print(res); print("PASS" if all(res.values()) else "FAIL")
