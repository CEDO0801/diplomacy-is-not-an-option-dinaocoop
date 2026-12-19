"""Branch link in the guest's profile (feature "branchlink", 0.3.1). Mission 1a (id 2): the host opens the branch panel
with the mission's data and confirms "other branch"; the game adds the panel's campaign link to the host profile and
starts the other mission. The guest's profileData.json must get the same link. Test profiles only (QA-A / QA-B)."""
import os, re, time, json
from start_pair import ps
from common import until
from drv import wait_port
off = os.environ.get("DINAO_COOP_OFF", ""); pre = f"$env:DINAO_COOP_OFF='{off}'; " if off else ""
LL = os.path.expandvars(r"%USERPROFILE%/AppData/LocalLow/Door 407/DiplomacyIsNotAnOptionQA-{}/DNOPersistentData")
import shutil
def pfile(c):
    d = LL.format(c); p = open(d + "/profile", encoding="utf-8-sig").read().strip().strip(chr(0)); return f"{d}/{p}/profileData.json"
def links(c):
    d = LL.format(c); p = open(d + "/profile", encoding="utf-8-sig").read().strip().strip(chr(0))
    t = open(f"{d}/{p}/profileData.json", encoding="utf-8-sig").read()
    return {int(x) for m in re.findall(r'"(?:completedLinks|allCompletedLinks)"\s*:\s*\[([^\]]*)\]', t) for x in m.split(",") if x.strip()}

ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
for c in "AB": shutil.copy(pfile(c), pfile(c) + ".bak")  # restored at the end: the run can repeat (test profiles only)
la0, lb0 = links("A"), links("B")
ps(pre + r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(pre + r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = wait_port(47811, 180); until(a, lambda s: s.get("scene") == "MainMenu", 150, "host menu")
for _ in range(40):
    if a.cmd("saves").get("ok"): break
    time.sleep(2)
a.cmd("campaignstart 2"); t0 = time.time()
while time.time() - t0 < 200 and not a.cmd("continue").get("ok"): time.sleep(2)
b = wait_port(47812, 180)
for i in range(80):
    if i % 10 == 0 and a.cmd("status").get("timeScale") == 0: a.cmd("timecmd 3")
    try: s = b.cmd("status")
    except Exception: time.sleep(10); b = wait_port(47812, 60); continue
    if s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0: break
    time.sleep(3)
time.sleep(5)
lbj = links("B"); print("guest links new after join, before the choice:", lbj - lb0)
print("host show", a.cmd("branchpanel show 777")); time.sleep(2)
print("host other", a.cmd("branchpanel other")); time.sleep(25)
la1, lb1 = links("A"), links("B")
newA, newB = la1 - la0, lb1 - lb0
log = [l.strip()[:160] for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if "choice:" in l][-4:]
print("host new links", newA, "guest new links", newB, "guest log", log)
sent = [int(m) for l in open("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") for m in re.findall(r"sent other .*link (-?\d+)", l)]
link = sent[-1] if sent else None; print("link sent", link, "guest had it before", link in lb0)
res = {"host sent a link": bool(link), "host profile has it": link in la1, "guest profile has it": link in lb1}
print(res); print("PASS" if all(res.values()) else "FAIL")
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
for c in "AB": shutil.copy(pfile(c) + ".bak", pfile(c))
