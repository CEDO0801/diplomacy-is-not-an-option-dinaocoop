"""0.3.8: playtest 0.3.7 #4 (A): host opens the campaign map -> the guest's menu follows; #5 (B): guest skip/pause in
the start cutscene played in its menu -> "Nur der Host kann ..." shows on the co-op overlay (in-game shot);
#22 (F): herd animals (Boids) move on the guest like on the host. Both start in the main menu."""
import time, re, math
from start_pair import ps
from common import until
from drv import wait_port

ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = wait_port(47811, 180); until(a, lambda s: s.get("scene") == "MainMenu", 150, "host menu")
b = wait_port(47812, 180); until(b, lambda s: s.get("scene") == "MainMenu", 150, "guest menu")
time.sleep(8)
fails = []
def check(name, cond):
    print(("ok   " if cond else "FAIL ") + name)
    if not cond: fails.append(name)
P = lambda d: d.cmd("cutscene state").get("inPlay")
def wait_play(d, want, secs=20):
    t = time.time()
    while time.time() - t < secs:
        if P(d) == want: return want
        time.sleep(1)
    return P(d)

# --- A
g0 = b.cmd("campmap state").get("open"); a.cmd("campmap open 0"); time.sleep(3)
g1 = b.cmd("campmap state").get("open"); print("guest map before/after host open:", g0, g1)
check("guest follows the host onto the campaign map", g1 in (True, "True"))

# --- B
camp = a.cmd("campaign").get("list", "").split("~")
withcut = [int(x.split()[0]) for x in camp if "ONLYCUTSCENE" not in x and " cutscene " in x and x.split()[0].isdigit()]
M = withcut[0]; a.cmd(f"mapstart {M}")
t = time.time()
while time.time() - t < 240:
    try:
        if a.cmd("status").get("scene") == "GameWorld" and P(a): break
        a.cmd("continue")
    except Exception: time.sleep(5); a = wait_port(47811, 60)
    time.sleep(2)
gp = wait_play(b, True, 20); print("cutscene host", P(a), "guest", gp)
check("start cutscene on the guest", gp is True)
b.cmd("cutscene skip"); time.sleep(0.5)
btn = b.cmd("coopui buttons").get("result", "")
b.cmd("shot D:/coop-test/dinao/logs/cutnotice_guest.png"); time.sleep(1)
print("guest overlay:", btn[:160])
check("guest skip blocked: still playing", P(b) is True)
check("notice 'Nur der Host kann' on the overlay", "notice:Nur der Host kann" in btn)
time.sleep(3); a.cmd("cutscene skip")
check("host skip ends both", wait_play(a, False, 20) is False and wait_play(b, False, 20) is False)
gs = None
for i in range(80):
    if i % 10 == 0 and a.cmd("status").get("timeScale") == 0: a.cmd("timecmd 3")
    try: gs = b.cmd("status")
    except Exception: time.sleep(10); b = wait_port(47812, 60); continue
    if gs.get("scene") == "GameWorld" and gs.get("timeScale", 0) > 0: break
    time.sleep(3)
check("guest in the game", (gs or {}).get("scene") == "GameWorld")

# --- F: boid positions, guest vs host, twice 5 s apart
def boids(d):
    out = []
    for i in d.cmd("find Boid 3000").get("ids", "").split():
        if "Unity.Entities.Disabled" in d.cmd(f"comps {i}").get("comps", ""): continue  # the guest's own, hidden at join
        m = re.findall(r"(-?[\d.]+)f", d.cmd(f"get {i} Translation").get("value", ""))
        if m: out.append((float(m[0]), float(m[2])))
    return out
time.sleep(8)
h1, g1 = boids(a), boids(b); time.sleep(5); h2, g2 = boids(a), boids(b)
def moved(p, q): return sum(1 for x in p if min((math.dist(x, y) for y in q), default=0) > 0.5)
def near(p, q): return sorted(min((math.dist(x, y) for y in q), default=99) for x in p)
print(f"boids host {len(h1)} guest {len(g1)}; guest moved {moved(g1, g2)} of {len(g1)}, host moved {moved(h1, h2)}")
nd = near(g2, h2); print("guest->host nearest:", [round(x, 1) for x in nd[:5]], "...", [round(x, 1) for x in nd[-3:]])
if h1:
    check("same boid count", len(h2) == len(g2))
    check("guest boids move when the host's do", moved(g2, g1) >= moved(h2, h1) // 2)
    check("guest boids where the host's are (all within 8 m; reading one side takes 1-2 s)", nd and nd[-1] < 8)
else:
    print("no boids in this mission: F nicht geprüft here")
errs = [l.strip()[:160] for p in ("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", "D:/coop-test/dinao/B/BepInEx/dinao_coop.log") for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
print("campflow guest:", [l.strip()[19:120] for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if "campflow:" in l or "cutskip:" in l][-6:])
print("errors:", len(errs), errs[:2])
print("PASS" if not fails and not errs else f"FAIL {fails}")
