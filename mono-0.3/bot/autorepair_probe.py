"""Playtest 0.3.0 #23: auto repair on/off for the guest. The guest selects a house and sends BuildingAutoRepairCommand
twice (as the building panel button does); the host's house must toggle AutoRepair each time, and the guest's copy
must show the same state (the button reads it). A = host, B = guest, tcp. Log: logs/autorepair.jsonl"""
import json, subprocess, time
from common import boot, until, guest_log
from drv import wait_port
HOSTLOG = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"
OUT = "D:/coop-test/dinao/logs/autorepair.jsonl"
def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = boot(47811, "test 1"); b = wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in game", every=3)
time.sleep(8)
def houses(d):
    out = []
    for i in d.cmd("find BuildingBase 400").get("ids", "").split():
        if "value=91;" in d.cmd(f"get {i} ObjectId").get("value", "") and "Unity.Entities.Disabled" not in d.cmd(f"comps {i}").get("comps", ""):
            out.append(i)
    return out
def ar(d, ids):
    return sum("AutoRepair" in d.cmd(f"comps {i}").get("comps", "").replace("AutoRepairGlobal", "") for i in ids)
ha, hb = houses(a), houses(b)
tb = hb[-1]
# the host's twin: same position
pos = b.cmd(f"get {tb} Translation").get("value", "")
ta = next((i for i in ha if a.cmd(f"get {i} Translation").get("value", "") == pos), ha[-1])
def glob(d): return "globalAutoRepairOn" in d.cmd("gs CommonState")["state"]
g = [(glob(a), glob(b))]
# global button by the guest: the host's global state must flip, and the guest must show it
b.cmd("cmd AutoRepairGlobalCommand late"); time.sleep(3); g.append((glob(a), glob(b)))
if g[-1][0]:  # still on: per-building toggles do nothing while global is on (also on the host itself)
    b.cmd("cmd AutoRepairGlobalCommand late"); time.sleep(3); g.append((glob(a), glob(b)))
states = [(ar(a, [ta]), ar(b, [tb]))]
for k in range(2):
    b.cmd(f"tag {tb} + Selected"); time.sleep(0.5)
    b.cmd("cmd BuildingAutoRepairCommand late"); time.sleep(2.5)
    b.cmd(f"tag {tb} - Selected"); time.sleep(2)
    states.append((ar(a, [ta]), ar(b, [tb])))
host = [s[0] for s in states]; guest = [s[1] for s in states]
checks = {"guest global button flips the host": g[1][0] != g[0][0], "guest shows the host global state": all(x == y for x, y in g),"host toggles each click": host[1] != host[0] and host[2] != host[1],
          "guest shows the host state": guest == host}
gl = [l.strip()[19:180] for l in open(guest_log(), encoding="utf-8", errors="replace") if "AutoRepair" in l or "ERROR" in l]
hl = [l.strip()[19:220] for l in open(HOSTLOG, encoding="utf-8", errors="replace") if "AutoRepair" in l or "ERROR" in l]
ok = all(checks.values())
with open(OUT, "a", encoding="utf-8") as f: f.write(json.dumps(dict(checks=checks, glob=g, host=host, guest=guest, A=hl[-3:], B=gl[-3:], ok=ok)) + "\n")
print("global (host, guest):", g); print(json.dumps(checks), "host", host, "guest", guest); print("A:", hl[-3:]); print("B:", gl[-3:]); print("PASS" if ok else "FAIL")
