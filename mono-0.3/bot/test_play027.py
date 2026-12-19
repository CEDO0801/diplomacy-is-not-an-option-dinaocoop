"""0.2.7 playtest #3 #4 #9.1 #10 and the cursor: circle sizes, ray for both, ray stop, gems, ping. A host, B guest (tcp)."""
import time, re, sys
from start_pair import start
from place import pos
a, b = start(sys.argv[1] if len(sys.argv) > 1 else "test 1")
res = {}
A, B = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log", "D:/coop-test/dinao/B/BepInEx/dinao_coop.log"
def log(p, s): return [l.strip()[19:] for l in open(p, encoding="utf-8", errors="replace") if s in l]
pid = a.cmd("prefabs 99")["prefabs"].split()[0].split("(")[0]; a.cmd(f"spawn {pid} -80 0 -80"); time.sleep(5); a.cmd("souls 50000"); time.sleep(1)

def view(d): return [x.split() for x in d.cmd("spellview")["list"].split("|") if x]

# --- gems: 5 on the host, seen by the guest, taken away again
pk = [x for x in a.cmd("gems").get("ids", "").split()]
print("gem prefabs", a.cmd("gemspawn 6 -60 -60"))
time.sleep(2)
ga, gb = a.cmd("gems").get("count"), b.cmd("gems").get("count"); print("pickables host/guest", ga, gb); res["gems"] = ga == gb and ga > 0
a.cmd("shot D:/coop-test/dinao/logs/gems_host.png"); b.cmd("shot D:/coop-test/dinao/logs/gems_guest.png"); time.sleep(1)
a.cmd("gemkill 3"); time.sleep(2)
ga, gb = a.cmd("gems").get("count"), b.cmd("gems").get("count"); print("after taking 3", ga, gb); res["gems gone"] = ga == gb

# --- circle sizes of every spell: the owner's own circle against the copy on the other side
for ty, n in ((1, "meteor"), (2, "heal"), (3, "summon"), (6, "ray")):
    for who, o, oth in (("guest", b, a), ("host", a, b)):
        o.cmd("mouse 620 350"); time.sleep(.3); o.cmd(f"cmd SpellTypeChangeCommand param {ty} late"); time.sleep(1.5)
        e = (o.cmd("find SpellTarget 5").get("ids") or "").split()
        if not e: print(n, who, "no circle"); res[f"size {n} {who}"] = False; continue
        mine = [x[:2] for x in view(o) if x[-1] == "own"]; copy = [x[:2] for x in view(oth)]
        ok = len(mine) == 1 and mine == copy; print(f"{n} {who}: own {mine} other side {copy}", "ok" if ok else "DIFFERENT"); res[f"size {n} {who}"] = ok
        o.cmd("cmd SpellCancelCommand late"); time.sleep(1)

# --- placed targets: size on the guest = host
for ty, n in ((1, "meteor"), (3, "summon")):
    b.cmd("mouse 620 350"); time.sleep(.3); b.cmd(f"cmd SpellTypeChangeCommand param {ty} late"); time.sleep(1.5)
    e = (b.cmd("find SpellTarget 5").get("ids") or "").split(); p = pos(b, e[0])
    b.cmd("cmd SpellCastCommand late"); time.sleep(0.1); b.cmd("cmd SpellCancelCommand late"); time.sleep(0.7)
    x, y = view(a), view(b); print("placed", n, "host", x, "guest", y)
    res[f"placed {n}"] = bool(x) and x == y; time.sleep(6)

# --- ray: guest's follows, host's works at the same time, host keeps its own choice, guest's right click ends it at once
def ray(d): return d.cmd("rays")
a.cmd("mouse 700 300"); time.sleep(.2); a.cmd("cmd SpellTypeChangeCommand param 1 late"); time.sleep(1.2)
b.cmd("mouse 560 340"); time.sleep(.3); b.cmd("cmd SpellTypeChangeCommand param 6 late"); time.sleep(1.5); b.cmd("cmd SpellCastCommand late"); time.sleep(1.2)
st = a.cmd("gs CommonState")["state"]; print("host choice while the guest's ray runs:", [x for x in st.split() if "Spell" in x], ray(a), ray(b)); res["host keeps its spell"] = "Meteorite" in st
a.cmd("cmd SpellCancelCommand late"); time.sleep(.5); a.cmd("cmd SpellTypeChangeCommand param 6 late"); time.sleep(1.2); a.cmd("cmd SpellCastCommand late"); time.sleep(.8)
r1 = ray(a); print("both rays on host", r1, "guest", ray(b)); res["two rays"] = r1.get("flash") == 2 and ray(b).get("flash") == 2
t0 = time.time(); b.cmd("cmd SpellCancelCommand late")
while ray(a).get("flash", 0) > 1 and time.time() - t0 < 6: time.sleep(.05)
dt = time.time() - t0; print(f"guest ray gone on host after {dt:.2f} s", ray(a), ray(b)); res["ray stop"] = dt < 1.0
time.sleep(.3); tr = []
for k in range(8): a.cmd(f"mouse {700 - k * 25} 320"); time.sleep(.25); tr.append(ray(a).get("pos"))
print("host ray still follows the host", tr[:3], tr[-1]); res["host ray alive"] = len(set(tr)) > 3
a.cmd("cmd SpellCancelCommand late"); time.sleep(2)
res["rays end"] = ray(a).get("flash") == 0 and ray(b).get("flash") == 0; print("end", ray(a), ray(b))
tg = (b.cmd("find SpellTarget 5").get("count") or 0); print("guest circles left", tg); res["no circle left"] = tg == 0

# --- ping
for who, o, oth, lg in (("guest", b, a, A), ("host", a, b, B)):
    n = len(log(lg, "ping received")); sel0 = o.cmd("selids").get("ids")
    o.cmd("mouse 640 330"); time.sleep(.3); o.cmd("keydown LeftAlt"); time.sleep(.2); o.click(0, 640, 330); time.sleep(.3); o.cmd("keyup LeftAlt"); time.sleep(.8)
    got = log(lg, "ping received")[n:]; print("ping from", who, got); res[f"ping {who}"] = len(got) == 1
oth.cmd("shot D:/coop-test/dinao/logs/ping_other.png"); time.sleep(1.2)
for who, o, oth, lg in (("guest", b, a, A),):  # off screen: the other looks elsewhere
    c0 = oth.cmd("camat"); n = len(log(lg, "ping received"))
    o.cmd("mouse 420 200"); time.sleep(.3); o.cmd("keydown LeftAlt"); time.sleep(.2); o.click(0, 420, 200); time.sleep(.3); o.cmd("keyup LeftAlt"); time.sleep(.5)
    for k in range(12): oth.cmd("keydown S"); time.sleep(.15); oth.cmd("keyup S")
    time.sleep(.3); oth.cmd("shot D:/coop-test/dinao/logs/ping_edge.png"); time.sleep(1)
    m = oth.cmd("pingmarker"); print("marker", m, oth.cmd("camat"))
    if m.get("x"): oth.click(0, m["x"], m["y"]); time.sleep(1)
    print("camera after the click", oth.cmd("camat"), log(lg, "ping received")[-1:]); res["ping jump"] = bool(m.get("x"))
errs = [l for p in (A, B) for l in log(p, "ERROR")]; print("errors", len(errs), errs[:3])
print(res); print("PASS" if all(res.values()) and not errs else "FAIL")
