"""Cutscene pause and speed: the host decides (feature "cutpause", 0.3.1, owner decision 2026-12-07). Mission 1a (id 2);
"cutscene play" starts the same cutscene on both sides. Checks: the guest's pause key and speed toggle are blocked; the
host's pause, resume and speed reach the guest. Usage: cutpause_probe.py. Appends to logs/cutpauseprobe.jsonl."""
import os, time, json
from start_pair import ps
from common import until
from drv import wait_port
OUT = "D:/coop-test/dinao/logs/cutpauseprobe.jsonl"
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
PLAY = "play"  # the 1a branch cutscene startScene (has a timeline; endScene has none, 2026-12-07)
C = lambda d, op="state": d.cmd(f"cutscene {op}")
def wait_play(d, want, secs=12):
    t = time.time()
    while time.time() - t < secs:
        s = C(d)
        if s.get("inPlay") == want: return s
        time.sleep(1)
    return C(d)
r["play A"] = C(a, PLAY); r["play B"] = C(b, PLAY)
r["host playing"] = wait_play(a, True); r["guest playing"] = wait_play(b, True); time.sleep(2)
# 1. the guest presses pause and clicks the speed toggle
C(b, "pause"); C(b, "fast"); time.sleep(3)
r["guest after own pause+fast"] = C(b); r["host after guest pause+fast"] = C(a)
# 2. the host pauses, then resumes, then speeds up
r["host pause"] = C(a, "pause"); time.sleep(3); r["guest after host pause"] = C(b)
C(a, "pause"); time.sleep(3); r["guest after host resume"] = C(b)
C(a, "fast"); time.sleep(3); r["host after fast"] = C(a); r["guest after host fast"] = C(b)
C(a, "skip"); time.sleep(3)  # startScene: the game's Skip throws (stayOnEnd), only the host's send matters here
r["alive"] = {"host": a.cmd("status").get("scene"), "guest": b.cmd("status").get("scene")}
g = lambda k, f: r[k].get(f)
r["checks"] = {
    "cutscene plays on both": g("host playing", "inPlay") is True and g("guest playing", "inPlay") is True,
    "guest pause blocked": g("guest after own pause+fast", "paused") is False and g("host after guest pause+fast", "paused") is False,
    "guest speed blocked": g("guest after own pause+fast", "fast") is False,
    "host pause reaches guest": g("guest after host pause", "paused") is True,
    "host resume reaches guest": g("guest after host resume", "paused") is False,
    "host speed reaches guest": g("host after fast", "fast") is True and g("guest after host fast", "fast") is True,
}
r["B log"] = [l.strip()[:200] for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if "cutskip:" in l][-10:]
open(OUT, "a", encoding="utf-8").write(json.dumps(r, ensure_ascii=False) + chr(10))
print(json.dumps(r["checks"]), r["alive"]); print("PASS" if all(r["checks"].values()) else "FAIL")
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
