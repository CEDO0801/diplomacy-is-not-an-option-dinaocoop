"""Campaign WaveDestroy (inventory 2026-12-02: WaveDestroy triggers and their messages only on the host, mission 1a).
Starts mission <id> (default 2 = 1a), guest joins, runs at speed 4 (timecmd 5) and every 15 s compares the WaveHolder
entities (driver "waveholders") and the trigger counts ("triggers") of host and guest. Usage: wave_probe.py [id] [minutes].
Appends to logs/waveprobe.jsonl; stops the tests at the end."""
import sys, os, time, json
from start_pair import ps
from common import until
from drv import wait_port
OUT = "D:/coop-test/dinao/logs/waveprobe.jsonl"
mid = sys.argv[1] if len(sys.argv) > 1 else "2"; minutes = float(sys.argv[2]) if len(sys.argv) > 2 else 4
off = os.environ.get("DINAO_COOP_OFF", ""); pre = f"$env:DINAO_COOP_OFF='{off}'; " if off else ""

ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(pre + r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(pre + r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = wait_port(47811, 180); until(a, lambda s: s.get("scene") == "MainMenu", 150, "host menu")
for _ in range(40):
    if a.cmd("saves").get("ok"): break
    time.sleep(2)
r = {"id": mid, "off": off, "start": a.cmd(f"campaignstart {mid}").get("name"), "samples": []}
t0 = time.time()
while time.time() - t0 < 200 and not a.cmd("continue").get("ok"): time.sleep(2)
b = wait_port(47812, 180)
for _ in range(80):
    try: s = b.cmd("status")
    except Exception: s = None; time.sleep(10); b = wait_port(47812, 60); continue
    if s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0: break
    time.sleep(3)
a.cmd("timecmd 5")
wt = a.cmd("wavetable"); r["wavetable"] = wt.get("list", "")
if os.environ.get("WAVESET") == "1":  # bring wave 0 now (did not spawn it in 1a, 2026-12-06) and destroy it as soon as it has fully spawned
    cnt = wt.get("list", "0:0/0").split()[0].split("/")[1]
    r["waveset"] = a.cmd(f"waveset 0 0 {cnt}").get("list", "")
end = time.time() + minutes * 60; killed = 0

def trig(d):
    t = d.cmd("triggers"); return " ".join(x for x in t.get("list", "").split() if x.startswith("WaveDestroy")) + " | q " + t.get("quests", "") + " | m " + t.get("msgs", "")

while time.time() < end:
    if a.cmd("status").get("timeScale") == 0: a.cmd("timecmd 5")
    if os.environ.get("FAST", "1") == "1" and killed < 2 and "/f1/" in a.cmd("waveholders").get("list", ""):
        time.sleep(3); r.setdefault("kills", []).append(a.cmd("wavekill").get("n")); killed += 1
    smp = {"t": round(time.time() - t0)}
    for name, d in (("host", a), ("guest", b)):
        try: smp[name] = {"wh": d.cmd("waveholders").get("list", "")[:600], "trig": trig(d)[:400]}
        except Exception as e: smp[name] = {"err": type(e).__name__}
    r["samples"].append(smp); print(json.dumps(smp, ensure_ascii=False)[:900])
    time.sleep(15)
for c in "AB": r[c + " log"] = [l.strip()[:220] for l in open(f"D:/coop-test/dinao/{c}/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if "wave trigger" in l or "wavekill" in l][-10:]
open(OUT, "a", encoding="utf-8").write(json.dumps(r, ensure_ascii=False) + "\n")
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
