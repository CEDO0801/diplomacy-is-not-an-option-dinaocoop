"""The host's chosen spell must survive every guest spell (0.2.8). Many casts of every kind. Copies started here."""
import sys, time
from start_pair import start
a, b = start(); N = int(sys.argv[1]) if len(sys.argv) > 1 else 30
pid = a.cmd("prefabs 99")["prefabs"].split()[0].split("(")[0]; a.cmd(f"spawn {pid} -80 0 -80"); time.sleep(5); a.cmd("souls 90000"); time.sleep(1)
def sp(d): return next((x.split("=")[1] for x in d.cmd("gs CommonState")["state"].split() if x.startswith("activeSpell")), "?")
names = {1: "Meteorite", 2: "Heal", 3: "Summon"}
bad = []; n = 0
for k in range(N):
    h = (2, 1, 3)[k % 3]; g = (3, 6, 1, 2)[k % 4]
    a.cmd("mouse 760 300")
    for _ in range(3):
        a.cmd(f"cmd SpellTypeChangeCommand param {h} late"); time.sleep(.6)
        if sp(a) == names[h]: break
    if sp(a) != names[h]: print(k, "host could not choose", names[h], sp(a)); bad.append(("choose", k)); continue
    b.cmd("mouse 560 340"); b.cmd(f"cmd SpellTypeChangeCommand param {g} late"); time.sleep(.7)
    b.cmd("cmd SpellCastCommand late"); time.sleep(1.6); n += 1
    s = sp(a); c = a.cmd("find SpellTarget 3").get("count")
    if s != names[h] or c != 1: bad.append((k, "guest", g, "host had", names[h], "now", s, "circles", c)); print(bad[-1], flush=True)
    if g == 6: b.cmd("cmd SpellCancelCommand late"); time.sleep(.8)
    b.cmd("cmd SpellCancelCommand late"); time.sleep(.3)
print("casts", n, "lost", len(bad)); print("PASS" if not bad and n else "FAIL")
