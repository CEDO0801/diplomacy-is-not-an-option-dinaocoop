"""Campaign branch choice: the host decides, the guest follows (ChoiceSync, 2026-12-06). Mission 1a (id 2), the probe
command "branchpanel" opens the cutscene's branch panel directly (the real trigger needs a unit near a map spot).
Checks: guest clicks are blocked; the host's "stay" closes the guest's open panel; a "stay" before the guest's panel
opens closes it as soon as it opens. Usage: choice_probe.py. Appends to logs/choiceprobe.jsonl."""
import os, time, json
from start_pair import ps
from common import until
from drv import wait_port
OUT = "D:/coop-test/dinao/logs/choiceprobe.jsonl"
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
time.sleep(5)
P = lambda d, op="state": d.cmd(f"branchpanel {op}")
# 1. guest panel open, guest clicks both buttons
r["guest show"] = P(b, "show"); time.sleep(2)
r["guest left"] = P(b, "left"); time.sleep(1)
r["guest right"] = P(b, "right"); time.sleep(1)
r["guest after clicks"] = P(b)
# 2. host shows and stays -> guest panel closes
r["host show"] = P(a, "show"); time.sleep(2)
r["host close"] = P(a, "close"); time.sleep(4)
r["guest after host stay"] = P(b)
# 3. host stays first, then the guest's panel opens -> closes by itself
P(a, "show"); time.sleep(2); P(a, "close"); time.sleep(3)
P(b, "show"); time.sleep(4)
r["guest late panel"] = P(b)
r["alive"] = {"host": a.cmd("status").get("scene"), "guest": b.cmd("status").get("scene")}
r["checks"] = {
    "guest clicks blocked": r["guest after clicks"].get("open") is True and not r["guest after clicks"].get("confirm"),
    "host stay closes guest": r["guest show"].get("open") is True and r["guest after host stay"].get("open") is False,
    "late panel closes": r["guest late panel"].get("open") is False,
}
r["B log"] = [l.strip()[:200] for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if "choice:" in l][-10:]
open(OUT, "a", encoding="utf-8").write(json.dumps(r, ensure_ascii=False) + "\n")
print(json.dumps({k: r[k] for k in ("checks", "alive", "guest show", "guest after clicks", "guest after host stay", "guest late panel")}, ensure_ascii=False))
print("\n".join(r["B log"]))
print("PASS" if all(r["checks"].values()) else "FAIL")
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
