"""Guest campaign progress (2026-12-06): does the guest's own profile count a mission the host won? Mission 1a (id 2),
the host wins with "endmission win"; compares profileData.json of both test copies before and after. Read only."""
import os, time, json
from start_pair import ps
from common import until
from drv import wait_port
OUT = "D:/coop-test/dinao/logs/progressprobe.jsonl"
off = os.environ.get("DINAO_COOP_OFF", ""); pre = f"$env:DINAO_COOP_OFF='{off}'; " if off else ""

ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(pre + r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(pre + r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = wait_port(47811, 180); until(a, lambda s: s.get("scene") == "MainMenu", 150, "host menu")
for _ in range(40):
    if a.cmd("saves").get("ok"): break
    time.sleep(2)
r = {"off": off, "start": a.cmd("campaignstart 2").get("name")}
t0 = time.time()
while time.time() - t0 < 200 and not a.cmd("continue").get("ok"): time.sleep(2)
b = wait_port(47812, 180)
for i in range(80):
    if i % 10 == 0 and a.cmd("status").get("timeScale") == 0: a.cmd("timecmd 3")  # briefing pauses the host; the join waits for its clock
    try: s = b.cmd("status")
    except Exception: time.sleep(10); b = wait_port(47812, 60); continue
    if s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0: break
    time.sleep(3)
import os.path
LL = os.path.expandvars(r"%USERPROFILE%/AppData/LocalLow/Door 407/DiplomacyIsNotAnOptionQA-{}/DNOPersistentData")
def prof(c):
    d = LL.format(c); p = open(d + "/profile", encoding="utf-8-sig").read().strip().strip(chr(0)); f = f"{d}/{p}/profileData.json"
    j = json.load(open(f, encoding="utf-8-sig"))
    return {"mtime": round(os.path.getmtime(f)), "missions": j.get("completedMissionsData"), "ids": j.get("completedMissionIds"), "links": j.get("campaignProfile", {}).get("completedLinks"), "all": j.get("campaignProfile", {}).get("allCompletedLinks")}
time.sleep(5)
r["before"] = {"A": prof("A"), "B": prof("B")}
r["win"] = a.cmd("endmission win"); time.sleep(30)
r["after"] = {"A": prof("A"), "B": prof("B")}
r["status"] = {"host": a.cmd("status").get("scene"), "guest": b.cmd("status").get("scene")}
for c in "AB": r[c + " changed"] = {k: (r["before"][c][k], r["after"][c][k]) for k in r["before"][c] if r["before"][c][k] != r["after"][c][k]}
r["B log"] = [l.strip()[:200] for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if "win" in l.lower()][-6:]
open(OUT, "a", encoding="utf-8").write(json.dumps(r, ensure_ascii=False) + chr(10))
for k in ("win", "status", "A changed", "B changed"): print(k, json.dumps(r[k], ensure_ascii=False)[:600])
print(chr(10).join(r["B log"]))
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
