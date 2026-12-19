"""Campaign map, host decides (features "campmap" + "campstart", 0.3.1, playtest 0.3.0 #4 and #1, 2026-12-07).
Both wait in the main menu. 1) cutscene-only mission: the guest's map start is blocked; the host's start plays the
cutscene on both; the host's skip ends it on both. 2) mission 1a (id 2) from the host's map: its start cutscene
plays on the waiting guest too, the guest then loads the host's game. Appends to logs/campmapprobe.jsonl."""
import os, time, json
from start_pair import ps
from common import until
from drv import wait_port
OUT = "D:/coop-test/dinao/logs/campmapprobe.jsonl"
off = os.environ.get("DINAO_COOP_OFF", ""); pre = f"$env:DINAO_COOP_OFF='{off}'; " if off else ""

ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(pre + r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(pre + r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = wait_port(47811, 180); until(a, lambda s: s.get("scene") == "MainMenu", 150, "host menu")
b = wait_port(47812, 180); until(b, lambda s: s.get("scene") == "MainMenu", 150, "guest menu")
time.sleep(8)
camp = a.cmd("campaign").get("list", "").split("~")
only = [int(x.split()[0]) for x in camp if "ONLYCUTSCENE" in x and x.split()[0].isdigit()]
withcut = [int(x.split()[0]) for x in camp if "ONLYCUTSCENE" not in x and " cutscene " in x and x.split()[0].isdigit()]
r = {"off": off, "onlycutscene": only, "with start cutscene": withcut, "campaign": camp}
P = lambda d: d.cmd("cutscene state").get("inPlay")
def wait_play(d, want, secs=20):
    t = time.time()
    while time.time() - t < secs:
        if P(d) == want: return want
        time.sleep(1)
    return P(d)
import sys
PART = sys.argv[1] if len(sys.argv) > 1 else "start"
r["part"] = PART
if PART == "only":  # the only cutscene-only mission (m6_end) blocks skipping in its data, so no skip check here
    m = only[0]
    r["guest mapstart"] = b.cmd(f"mapstart {m}"); time.sleep(6)
    r["guest plays after own start"] = P(b); r["host plays after guest start"] = P(a)
    r["host mapstart"] = a.cmd(f"mapstart {m}")
    r["host plays"] = wait_play(a, True); r["guest plays after host start"] = wait_play(b, True)
    r["host state"] = a.cmd("cutscene state"); r["guest state"] = b.cmd("cutscene state")
else:  # a mission with a start cutscene from the host's map: the start cutscene on the waiting guest, the host's skip, then the guest loads in
    M = withcut[0]; r["mission"] = M
    r["guest mapstart 2"] = b.cmd(f"mapstart {M}"); time.sleep(6)
    r["guest scene after own start"] = b.cmd("status").get("scene"); r["guest plays after own start"] = P(b)
    r["host mapstart 2"] = a.cmd(f"mapstart {M}")
    # map start, loader ("continue"), then the start cutscene in the host's new world (StartInit); the guest waits in its menu
    t = time.time()
    while time.time() - t < 240:
        try:
            if a.cmd("status").get("scene") == "GameWorld" and P(a): break
            a.cmd("continue")
        except Exception: time.sleep(5); a = wait_port(47811, 60)
        time.sleep(2)
    r["host start cutscene"] = wait_play(a, True, 10); r["guest start cutscene"] = wait_play(b, True, 15)
    r["host state"] = a.cmd("cutscene state"); r["guest state"] = b.cmd("cutscene state")
    r["scenes during cutscene"] = [a.cmd("status").get("scene"), b.cmd("status").get("scene")]
    # playtest 0.3.1: the guest's skip in its menu is blocked, the hint shows via the co-op menu (game box throws there)
    GL = "D:/coop-test/dinao/B/BepInEx/dinao_coop.log"; n0 = sum(1 for _ in open(GL, encoding="utf-8", errors="replace"))
    r["guest skip in menu"] = b.cmd("cutscene skip"); time.sleep(1.5); r["guest plays after own skip"] = P(b)
    r["guest notice lines"] = [l.strip()[19:140] for i, l in enumerate(open(GL, encoding="utf-8", errors="replace")) if i >= n0 and "cutskip:" in l]
    time.sleep(4); r["host skip"] = a.cmd("cutscene skip")
    r["host cutscene after skip"] = wait_play(a, False, 20); r["guest cutscene after host skip"] = wait_play(b, False, 20)
gs = None
for i in range(60 if PART != "only" else 0):
    if i % 10 == 0 and a.cmd("status").get("timeScale") == 0: a.cmd("timecmd 3")
    try: gs = b.cmd("status")
    except Exception: time.sleep(10); b = wait_port(47812, 60); continue
    if gs.get("scene") == "GameWorld" and gs.get("timeScale", 0) > 0: break
    time.sleep(3)
r["guest final"] = {k: (gs or {}).get(k) for k in ("scene", "timeScale")}
r["alive"] = {"host": a.cmd("status").get("scene"), "guest": b.cmd("status").get("scene")}
if PART == "only":
    r["checks"] = {
        "guest map start blocked": r["guest plays after own start"] is False and r["host plays after guest start"] is False,
        "host cutscene-only start reaches guest": r["host plays"] is True and r["guest plays after host start"] is True,
    }
else:
    r["checks"] = {
        "guest map start blocked": r["guest scene after own start"] == "MainMenu" and r["guest plays after own start"] is False,
        "start cutscene on waiting guest": r["host start cutscene"] is True and r["guest start cutscene"] is True and r["scenes during cutscene"][1] == "MainMenu",
        "guest skip in menu blocked, hint via menu": r["guest plays after own skip"] is True and any("notice via menu" in l for l in r["guest notice lines"]) and not any("notice: " in l for l in r["guest notice lines"]),
        "host skip ends guest cutscene": r["host cutscene after skip"] is False and r["guest cutscene after host skip"] is False,
        "guest loads in after it": r["guest final"]["scene"] == "GameWorld",
    }
r["B log"] = [l.strip()[:200] for l in open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if "campflow:" in l or "cutskip:" in l or "join" in l.lower() or "ERROR" in l][-16:]
r["A log"] = [l.strip()[:200] for l in open("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if "campflow:" in l or "cutskip:" in l or "ERROR" in l][-12:]
open(OUT, "a", encoding="utf-8").write(json.dumps(r, ensure_ascii=False, default=str) + chr(10))
print(json.dumps(r["checks"]), r["alive"]); print("B:", r["B log"]); print("A:", r["A log"])
print("PASS" if all(r["checks"].values()) else "FAIL")
if not os.environ.get("CAMP_KEEP"): ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")  # CAMP_KEEP=1: leave both in mission 1a
