"""Campaign inventory (2026-12-01): start campaign missions on the host, guest joins, time runs fast, compare what the mission
scripts do on both copies, unit counts, errors, crashes. No mod change. Usage: campaign_inventory.py list | <id> [<id>...]"""
import sys, time, json
from collections import Counter
from start_pair import ps
from common import until
from drv import wait_port, Driver
A, B = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log", "D:/coop-test/dinao/B/BepInEx/dinao_coop.log"
OUT = "D:/coop-test/dinao/logs/campaign.jsonl"


def errs(p): return [l.strip()[19:200] for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l or "failed:" in l or "exception" in l.lower()]


def boot():
    ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
    ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
    ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
    a = wait_port(47811, 180); until(a, lambda s: s.get("scene") == "MainMenu", 150, "host menu")
    for _ in range(40):
        if a.cmd("saves").get("ok"): break
        time.sleep(2)
    return a


def story(d): return [l for l in d.cmd("story").get("lines", "").split("~") if l]


def kinds(lines): return Counter(l.split(" ", 1)[1].split("(")[0] for l in lines)


def alive(d):
    try: return d.cmd("status")
    except Exception: return None


def units(d):
    try:
        u = d.cmd("census"); return u.get("counts") or u.get("count") or str(u)[:160]
    except Exception as e: return str(e)[:60]


def mission(mid, minutes=2.0):
    r = {"id": mid}
    a = boot(); r["start"] = a.cmd(f"campaignstart {mid}")
    if not r["start"].get("ok"): return r
    t0 = time.time()
    while time.time() - t0 < 200:
        if a.cmd("continue").get("ok"): break
        time.sleep(2)
    else: r["host"] = "no continue"; return r
    for _ in range(15):
        s = alive(a)
        if s is None: r["host"] = "CRASH at start"; return r
        if s.get("timeScale", 0) > 0: break
        time.sleep(2)
    else: a.cmd("timecmd 3")
    time.sleep(3); r["host"] = a.cmd("status").get("scene")
    b = wait_port(47812, 180)
    try: until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 240, "guest in mission", every=3); r["guest joined"] = True
    except (SystemExit, OSError) as e: r["guest joined"] = False; r["why"] = str(e)[:150]; r["errors"] = errs(A)[:3] + errs(B)[:3]; return r
    time.sleep(8); r["units at join"] = (units(a), units(b)); at = len(story(a))
    for d, n in ((a, "host"), (b, "guest")): d.cmd(f"shot D:/coop-test/dinao/logs/camp_{mid}_{n}0.png")
    a.cmd("timecmd 5"); end = time.time() + minutes * 60; r["samples"] = []
    while time.time() < end:
        time.sleep(30)
        sa, sb = alive(a), alive(b)
        if sa is None or sb is None: r["crash"] = ("host" if sa is None else "") + ("guest" if sb is None else ""); break
        r["samples"].append((sa.get("timeScale"), sb.get("timeScale"), units(a), units(b)))
        if sa.get("timeScale") == 0: a.cmd("timecmd 5")
    if "crash" not in r:
        a.cmd("timecmd 3"); time.sleep(4)
        la, lb = story(a), story(b); r["host story"] = la; r["guest story"] = lb
        ca, cb = kinds(la[at:]), kinds(lb); r["after join host/guest"] = {k: (ca.get(k, 0), cb.get(k, 0)) for k in sorted(set(ca) | set(cb))}
        r["hall"] = (a.cmd("status").get("scene"), b.cmd("status").get("scene"))
        for d, n in ((a, "host"), (b, "guest")): d.cmd(f"shot D:/coop-test/dinao/logs/camp_{mid}_{n}1.png")
        time.sleep(1.5)
    r["errors"] = errs(A)[:4] + errs(B)[:4]
    return r


if __name__ == "__main__":
    if sys.argv[1] == "list":
        a = boot(); print(a.cmd("campaign").get("list", "").replace("~", "\n")); sys.exit()
    for m in sys.argv[1:]:
        t = time.time()
        try: r = mission(int(m))
        except BaseException as e: r = {"id": m, "bot error": repr(e)[:200]}
        r["took"] = round(time.time() - t)
        open(OUT, "a", encoding="utf-8").write(json.dumps(r) + "\n")
        print(json.dumps({k: v for k, v in r.items() if k not in ("host story", "guest story", "samples")})[:900], flush=True)
