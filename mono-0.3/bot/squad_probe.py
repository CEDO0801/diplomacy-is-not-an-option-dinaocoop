"""Playtest 0.3.0 #24: control groups (Ctrl+1..9 = SquadCreateCommand, 1..9 = SelectSquadCommand) for the guest.
The guest selects 4 army units and makes group 1; then deselects and presses 1: the 4 units must be selected on the
guest again. Also reports the SquadMarker on host and guest. A = host, B = guest, tcp. Log: logs/squad.jsonl"""
import json, subprocess, time
from common import boot, until, guest_log
from drv import wait_port
HOSTLOG = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"
OUT = "D:/coop-test/dinao/logs/squad.jsonl"
def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = boot(47811, "test 1"); b = wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in game", every=3)
time.sleep(8)
def marked(d):
    ids = d.cmd("find SquadMarker 400").get("ids", "").split()
    return [i for i in ids if "markerType=0;" not in d.cmd(f"get {i} SquadMarker").get("value", "markerType=0;")]
def sel(d): return d.cmd("find Selected 100").get("ids", "").split()
def army(d):
    out = []
    for i in d.cmd("find UnitBase 400").get("ids", "").split():
        c = d.cmd(f"comps {i}").get("comps", "")
        if "Components.Enemy=" not in c and ("MeleeUnit" in c or "RangeUnit" in c) and "Disabled" not in c: out.append(i)
    return out
us = army(b)[:4]
r = {"units": len(us), "marked before": [len(marked(a)), len(marked(b))]}
for i in sel(b): b.cmd(f"tag {i} - Selected")
for i in us: b.cmd(f"tag {i} + Selected")
time.sleep(0.5)
b.cmd("cmd SquadCreateCommand param 1 late"); time.sleep(2.5)
r["marked after create"] = [len(marked(a)), len(marked(b))]
r["host sample"] = a.cmd(f"get {marked(a)[0]} SquadMarker").get("value", "") if marked(a) else ""
for i in sel(b): b.cmd(f"tag {i} - Selected")
time.sleep(1)
b.cmd("cmd SelectSquadCommand param 1 late"); time.sleep(2)
got = sel(b)
r["guest selected after 1"] = len(got); r["same units"] = sorted(got) == sorted(us)
r["host selected"] = len(sel(a))
for i in got: b.cmd(f"tag {i} - Selected")
checks = {"guest gets its group back": r["same units"] and len(us) == 4, "host selection untouched": r["host selected"] == 0}
gl = [l.strip()[19:200] for l in open(guest_log(), encoding="utf-8", errors="replace") if "Squad" in l or "ERROR" in l]
hl = [l.strip()[19:220] for l in open(HOSTLOG, encoding="utf-8", errors="replace") if "Squad" in l or "ERROR" in l]
ok = all(checks.values())
with open(OUT, "a", encoding="utf-8") as f: f.write(json.dumps(dict(checks=checks, r=r, A=hl[-3:], B=gl[-3:], ok=ok)) + "\n")
print(json.dumps(checks)); print(json.dumps(r)); print("A:", hl[-2:]); print("B:", gl[-2:]); print("PASS" if ok else "FAIL")
