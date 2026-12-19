"""Screen-edge alerts on the guest = host: the host tears down a house (homeless people) and a citizen dies (a body to
bury); both sides must list the same alert types and target counts. Then the guest clicks an alert: its camera must
jump to the place (camera moves). Local TCP, A = host, B = guest."""
import subprocess, time
from common import boot, until, guest_log
from drv import wait_port
HOSTLOG = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"
def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = boot(47811, "test 1"); b = wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in game", every=3)
time.sleep(8)
def show(label):
    aa, ab = a.cmd("alerts")["alerts"], b.cmd("alerts")["alerts"]
    print(f"{label}: host [{aa}] guest [{ab}]")
    return aa, ab
show("start")
# a house torn down by the host -> homeless
house = next(e for e in a.cmd("find BuildingBase 400")["ids"].split() if "value=91;" in a.cmd(f"get {e} ObjectId").get("value", ""))
a.cmd(f"tag {house} + Selected"); time.sleep(0.5); a.cmd("cmd BuildingDestroyCommand late"); time.sleep(1); a.cmd(f"tag {house} - Selected")
# a citizen dies -> a body to bury
cit = a.cmd("find Citizen 1")["ids"]
a.cmd(f"set {cit} Health currentHealth 0")
seen = set()
for i in range(8):
    time.sleep(2)
    aa, ab = show(f"t+{2 * i + 2}s")
    seen.add(aa)
aa, ab = show("final")
b.cmd("shot D:/coop-test/dinao/logs/alerts_guest.png"); a.cmd("shot D:/coop-test/dinao/logs/alerts_host.png")
ok = aa == ab and any(x for x in seen)
# camera jump: several citizens die (the alert stays a while), the guest clicks the Corpses alert (index 10)
import re
def wpos(d, e):
    v = d.cmd(f"get {e} Translation").get("value", "").replace("float3", "")
    return [float(t) for t in re.findall(r"-?\d+(?:\.\d+)?(?:E-?\d+)?", v)[:3]]
for c in a.cmd("find Citizen 6")["ids"].split()[:5]: a.cmd(f"set {c} Health currentHealth 0")
jumped = False
for _ in range(10):
    time.sleep(1)
    if "Corpses" in b.cmd("alerts")["alerts"]: break
th = b.cmd("find TownHall 1")["ids"]; tp = wpos(b, th)
s0 = b.cmd(f"toscreen {tp[0]} {tp[1]} {tp[2]}")
b.cmd("cmd ClickUIIndicatorLeftCommand param 10 late"); time.sleep(1.5)
s1 = b.cmd(f"toscreen {tp[0]} {tp[1]} {tp[2]}")
moved = abs(s1["x"] - s0["x"]) + abs(s1["y"] - s0["y"])
print(f"guest alerts [{b.cmd('alerts')['alerts']}] | camera moved {moved:.0f} px after the click")
b.cmd("shot D:/coop-test/dinao/logs/alerts_guest_jump.png")
ok = ok and moved > 30
errs = [l.strip()[:160] for p in (HOSTLOG, guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
print("errors:", len(errs), errs[:2]); print("PASS (alerts equal)" if ok and not errs else "FAIL")
