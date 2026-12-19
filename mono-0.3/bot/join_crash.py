"""Campaign join crash (inventory 2026-12-01): the guest crashes right after the keyframe in some missions (3 Natives,
3a, 6b, 7c, 9, 9bx, sometimes 4b, 8). Starts mission <id> on the host, lets the guest join, waits <secs>, reports
whether the guest is alive and its first errors. EXTRA_B=--burst-disable-compilation runs the guest's jobs managed so
the first exception shows instead of a native crash. Usage: join_crash.py <id> [runs] [secs]. Appends to logs/joincrash.jsonl."""
import sys, os, time, json, glob
from start_pair import ps
from common import until
from drv import wait_port
B = "D:/coop-test/dinao/B/BepInEx/"
OUT = "D:/coop-test/dinao/logs/joincrash.jsonl"
mid = sys.argv[1]; runs = int(sys.argv[2]) if len(sys.argv) > 2 else 1; secs = int(sys.argv[3]) if len(sys.argv) > 3 else 40
xb = os.environ.get("EXTRA_B", ""); off = os.environ.get("DINAO_COOP_OFF", "")
pre = f"$env:DINAO_COOP_OFF='{off}'; " if off else ""

def errs(p, n=6):
    try: L = open(p, encoding="utf-8", errors="replace").read().splitlines()
    except OSError: return []
    out = []
    for i, l in enumerate(L):
        if "Exception" in l or "ERROR" in l or "Error" in l[:40]:
            out.append(" | ".join(x.strip()[:160] for x in L[i:i + 3]))
            if len(out) >= n: break
    return out

def alive(d):
    try: return d.cmd("status")
    except Exception: return None

def proc():  # guest process state when the driver stops answering (hang vs. quit)
    return ps(r"Get-Process | ? { $_.Path -like 'D:\coop-test\dinao\B\*' } | % { '{0} resp={1} cpu={2:n0} ws={3:n0}MB' -f $_.Id,$_.Responding,$_.CPU,($_.WorkingSet64/1MB) }")

def dumps(): return set(glob.glob(os.path.expandvars(r"%TEMP%\Door 407\DiplomacyIsNotAnOptionQA-B\Crashes\*")))

for run in range(runs):
    r = {"id": mid, "run": run, "burst off": bool(xb), "off": off}; d0 = dumps()
    ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
    ps(pre + r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
    ps(pre + r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'" + (f",'{xb}'" if xb else ""))
    a = wait_port(47811, 180); until(a, lambda s: s.get("scene") == "MainMenu", 150, "host menu")
    for _ in range(40):
        if a.cmd("saves").get("ok"): break
        time.sleep(2)
    r["start"] = a.cmd(f"campaignstart {mid}").get("name")
    t0 = time.time()
    while time.time() - t0 < 200 and not a.cmd("continue").get("ok"): time.sleep(2)
    for _ in range(15):
        s = alive(a)
        if s and s.get("timeScale", 0) > 0: break
        time.sleep(2)
    else: a.cmd("timecmd 3")
    b = wait_port(47812, 180); joined = False
    for _ in range(80):
        s = alive(b)
        if s is None:
            r.setdefault("guest proc", []).append(proc())
            if len(r["guest proc"]) >= 4 or "resp=" not in r["guest proc"][-1]: break
            time.sleep(10)
            try: b = wait_port(47812, 60)  # a long load (mission 8: >40 s, 8 GB) breaks the old socket
            except Exception: pass
            continue
        if s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0: joined = True; break
        time.sleep(3)
    r["joined"] = joined
    if joined:
        for _ in range(secs // 2):
            if alive(b) is None: break
            if os.environ.get("CACHEDIAG") and "cache" not in r:  # probe CacheTrace: which unit breaks the space cache
                cb = b.cmd("cachebad")
                if cb.get("n"):
                    import re
                    r["cache"] = cb["bad"][:1500]
                    ids = list(dict.fromkeys(re.findall(r"Entity\((\d+:\d+)\)", cb["bad"])))[:4]
                    r["cache comps"] = {i: (b.cmd(f"comps {i}").get("comps", "")[:700], b.cmd(f"pos {i}")) for i in ids}
            time.sleep(2)
    time.sleep(3)
    r["guest proc end"] = proc(); r["guest alive"] = alive(b) is not None; r["host alive"] = alive(a) is not None
    r["new dumps"] = sorted(os.path.basename(x) for x in dumps() - d0)
    r["guest errors"] = errs(B + "LogOutput.log"); r["coop errors"] = errs(B + "dinao_coop.log", 4)
    print(json.dumps(r, ensure_ascii=False)[:1500]); open(OUT, "a", encoding="utf-8").write(json.dumps(r, ensure_ascii=False) + "\n")
ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'")
