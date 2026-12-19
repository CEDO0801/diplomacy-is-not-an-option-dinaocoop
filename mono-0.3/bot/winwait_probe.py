"""Win screen: the guest's "continue" waits for the host's (feature "winwait", 0.3.1, playtest 0.3.0 #6b, 2026-12-07).
Mission 1a (id 2). Host: endmission win. The guest clicks (button, then UI command), the host via the UI command. Checks: the win screen opens on both; the guest's click leaves it open; the
host's click closes it on the guest too. Usage: winwait_probe.py. Appends to logs/winwaitprobe.jsonl."""
import os, time, json
from start_pair import ps
from common import until
from drv import wait_port
OUT = "D:/coop-test/dinao/logs/winwaitprobe.jsonl"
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
    if i % 10 == 0 and a.cmd("status").get("timeScale") == 0: a.cmd("timecmd 3")
    try: s = b.cmd("status")
    except Exception: time.sleep(10); b = wait_port(47812, 60); continue
    if s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0: break
    time.sleep(3)
time.sleep(5)
W = lambda d: d.cmd("skipwinlose check").get("panel")
O = lambda d: d.cmd("skipwinlose check").get("open")
def wait_open(d, want, secs=20):
    t = time.time()
    while time.time() - t < secs:
        if W(d) == want: return want
        time.sleep(1)
    return W(d)
for _ in range(20):  # the briefing pauses the host; the win state needs a running clock
    if a.cmd("status").get("timeScale", 0) > 0: break
    a.cmd("timecmd 3"); time.sleep(2)
r["host timeScale"] = a.cmd("status").get("timeScale")
r["end"] = a.cmd("endmission win")
def wait_both(d, secs=30):  # panel shown and the game state flag set (the flag comes a moment after the panel)
    t = time.time()
    while time.time() - t < secs:
        c = d.cmd("skipwinlose check")
        if c.get("panel") and c.get("open"): return True
        time.sleep(1)
    return False
r["host open"] = wait_both(a); r["guest open"] = wait_both(b)
r["guest button"] = b.cmd("skipwinlose"); time.sleep(2); r["guest bridge"] = b.cmd("skipwinlose bridge"); time.sleep(4)
r["guest open after own click"] = W(b); r["guest state after own click"] = O(b); r["host open after guest click"] = W(a)
r["host bridge"] = a.cmd("skipwinlose bridge")
def st(d):
    try: c = d.cmd("skipwinlose check"); return [c.get("open"), c.get("panel"), d.cmd("status").get("scene")]
    except Exception: return "no reply"
r["after host click"] = []
for _ in range(8): r["after host click"].append({"host": st(a), "guest": st(b)}); time.sleep(4)
last = r["after host click"][-1]
r["host open after host click"] = last["host"][0] if isinstance(last["host"], list) else None
r["guest open after host click"] = last["guest"][0] if isinstance(last["guest"], list) else None
r["alive"] = {"host": a.cmd("status").get("scene"), "guest": b.cmd("status").get("scene")}
r["B log"] = [l.strip()[:200] for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if "campflow:" in l or "ERROR" in l][-10:]
r["A log"] = [l.strip()[:200] for l in open("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if "campflow:" in l][-10:]
r["checks"] = {
    "win screen on both": r["host open"] is True and r["guest open"] is True,
    # the harness's clicks do not leave the win screen even unblocked (control run winwait off, 2026-12-07), so the
    # blocking is checked in the guest's log: both paths (button, UI command) were stopped
    "guest click blocked": any("win-screen click (restart False) waits" in l for l in r["B log"]) and any("win-screen command (restart False) waits" in l for l in r["B log"]),
    "guest still on win screen": r["guest open after own click"] is True and r["guest state after own click"] is True,
    # the harness's host continue does not leave the win screen on the host itself either (2026-12-07, mission 1a, no
    # end cutscene), so the check is: the guest gets the host's continue and stays in the same state as the host
    "host continue reaches guest": any("guest follows the host off the win screen" in l for l in r["B log"]),
    "guest state = host state": all(x["host"] == x["guest"] for x in r["after host click"]),
}
open(OUT, "a", encoding="utf-8").write(json.dumps(r, ensure_ascii=False) + chr(10))
print(json.dumps(r["checks"]), r["alive"]); print("B:", r["B log"][-4:]); print("A:", r["A log"][-3:])
print(r["after host click"])
print("PASS" if all(r["checks"].values()) else "FAIL")
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
