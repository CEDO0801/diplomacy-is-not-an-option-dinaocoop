"""Playtest 0.3.1 #28: when the guest toggles auto repair on a selected building, the host's building panel flashed
open. The host selects nothing; the guest selects a house and clicks the per-building and the global auto repair
button (as in the playtest: AutoRepairGlobalCommand with the house selected) and trains in no building. Host log
"ui shows borrowed selection" = the host's UI consumed the guest's selection. The toggles must still work.
A host, B guest (tcp). Control: DINAO_COOP_OFF=uiquiet. Log: logs/uiflash.jsonl"""
import json, os, time
from start_pair import start, ps
HOSTLOG = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"
OUT = "D:/coop-test/dinao/logs/uiflash.jsonl"
a, b = start("test 1")
def houses(d):
    out = []
    for i in d.cmd("find BuildingBase 400").get("ids", "").split():
        if "value=91;" in d.cmd(f"get {i} ObjectId").get("value", "") and "Unity.Entities.Disabled" not in d.cmd(f"comps {i}").get("comps", ""):
            out.append(i)
    return out
def ar(d, i): return "AutoRepair" in d.cmd(f"comps {i}").get("comps", "").replace("AutoRepairGlobal", "")
def glob(d): return "globalAutoRepairOn" in d.cmd("gs CommonState")["state"]
def sel(d): return d.cmd("find Selected 100").get("ids", "").split()
for i in sel(a): a.cmd(f"tag {i} - Selected")
hb = houses(b)[-1]
pos = b.cmd(f"get {hb} Translation").get("value", "")
ha = next((i for i in houses(a) if a.cmd(f"get {i} Translation").get("value", "") == pos), None)
n0 = sum(1 for _ in open(HOSTLOG, encoding="utf-8", errors="replace"))
r = {"glob": [glob(a)], "house": [ar(a, ha)]}
if r["glob"][0]:  # per-building toggles only act while global is off
    b.cmd("cmd AutoRepairGlobalCommand late"); time.sleep(3); r["glob"].append(glob(a))
for k in range(3):
    b.cmd(f"tag {hb} + Selected"); time.sleep(0.5)
    b.cmd("cmd BuildingAutoRepairCommand late"); time.sleep(2.5)
    r["house"].append(ar(a, ha))
    b.cmd(f"tag {hb} - Selected"); time.sleep(1.5)
for k in range(2):
    b.cmd(f"tag {hb} + Selected"); time.sleep(0.5)
    b.cmd("cmd AutoRepairGlobalCommand late"); time.sleep(2.5)
    r["glob"].append(glob(a))
    b.cmd(f"tag {hb} - Selected"); time.sleep(1.5)
r["host selected"] = len(sel(a))
new = [l.strip()[19:160] for i, l in enumerate(open(HOSTLOG, encoding="utf-8", errors="replace")) if i >= n0]
leaks = [l for l in new if "ui shows borrowed selection" in l]
r["applied"] = sum("applied guest command" in l for l in new)
r["leaks"] = len(leaks)
h = r["house"]; g = r["glob"]
checks = {"host UI never showed the guest's selection": not leaks and r["applied"] >= 5,
          "per-building toggle still works": all(h[i] != h[i + 1] for i in range(len(h) - 1)),
          "global toggle still works": g[-1] != g[-2] and g[-2] != g[-3],
          "host selection untouched": r["host selected"] == 0}
ok = all(checks.values())
with open(OUT, "a", encoding="utf-8") as f: f.write(json.dumps(dict(off=os.environ.get("DINAO_COOP_OFF", ""), checks=checks, r=r, leak=leaks[:2], ok=ok)) + "\n")
print(json.dumps(checks)); print(json.dumps(r)); print(leaks[:2]); print("PASS" if ok else "FAIL")
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
