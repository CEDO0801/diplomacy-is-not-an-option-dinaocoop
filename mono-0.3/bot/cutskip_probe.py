"""Cutscene skip: only the host may skip (CutSkipSync, 2026-12-06). Mission 1a (id 2); the probe command "cutscene play"
starts the 1a branch cutscene on one side, as the mission script does on both. Checks: the guest's skip is blocked; the
host's skip ends the guest's cutscene; a host skip shortly before the guest's cutscene starts ends it too.
Usage: cutskip_probe.py. Appends to logs/cutskipprobe.jsonl."""
import os, time, json
from start_pair import ps
from common import until
from drv import wait_port
OUT = "D:/coop-test/dinao/logs/cutskipprobe.jsonl"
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
PLAY = "play mission0ChangeMissionBranchCutsceneStart endScene"  # stayOnEnd false: the game's Skip works (startScene throws)
C = lambda d, op="state": d.cmd(f"cutscene {op}")
def wait_play(d, want, secs=12):
    t = time.time()
    while time.time() - t < secs:
        s = C(d)
        if s.get("inPlay") == want: return s
        time.sleep(1)
    return C(d)
# 1. both play, the guest tries to skip
C(a, PLAY); C(b, PLAY)
r["host playing"] = wait_play(a, True); r["guest playing"] = wait_play(b, True)
r["guest skip"] = C(b, "skip"); time.sleep(5)
r["guest after own skip"] = C(b); r["host after guest skip"] = C(a)
# 2. the host skips
r["host skip"] = C(a, "skip")
r["host after skip"] = wait_play(a, False); r["guest after host skip"] = wait_play(b, False)
time.sleep(3)
# 3. host plays and skips first, the guest's cutscene starts 3 s later
C(a, PLAY); wait_play(a, True); C(a, "skip"); wait_play(a, False); time.sleep(3)
C(b, PLAY); time.sleep(2); r["guest late"] = wait_play(b, False, 15)
r["alive"] = {"host": a.cmd("status").get("scene"), "guest": b.cmd("status").get("scene")}
g = lambda k: r[k].get("inPlay")
r["checks"] = {
    "cutscene plays on both": g("host playing") is True and g("guest playing") is True,
    "guest skip blocked": g("guest after own skip") is True and g("host after guest skip") is True,
    "host skip ends guest": g("host after skip") is False and g("guest after host skip") is False,
    "late cutscene skipped": g("guest late") is False,
}
r["B log"] = [l.strip()[:200] for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if "cutskip:" in l][-10:]
open(OUT, "a", encoding="utf-8").write(json.dumps(r, ensure_ascii=False) + chr(10))
print(json.dumps({k: r[k] for k in ("checks", "alive")}, ensure_ascii=False))
print(chr(10).join(r["B log"]))
print("PASS" if all(r["checks"].values()) else "FAIL")
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
