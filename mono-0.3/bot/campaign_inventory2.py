"""Campaign inventory, part 2: patient joins for the big maps; triggers and quests after the host kills enemies and buildings;
win: what the guest shows and writes, then the next mission. Usage: campaign_inventory2.py join <ids> | act <ids> | win <id> <next>"""
import sys, time, json, os, glob, hashlib
import campaign_inventory as ci
from campaign_inventory import boot, story, alive, units, errs, A, B, ps
from drv import Driver
OUT = "D:/coop-test/dinao/logs/campaign2.jsonl"
PROF = os.path.expanduser(r"~\AppData\LocalLow\Door 407\DiplomacyIsNotAnOptionQA-")


def patient(port, pred, seconds):
    """status with a fresh connection each time: a copy that loads a big map does not answer for many seconds"""
    end, last = time.time() + seconds, None
    while time.time() < end:
        try:
            d = Driver(port, timeout=45); last = d.cmd("status")
            if pred(last): return d
        except Exception as e: last = repr(e)[:80]
        time.sleep(3)
    raise SystemExit(f"timeout {port}: {last}")


def ingame(s): return s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0


def start(mid):
    boot(); a = Driver(47811, timeout=60); r = a.cmd(f"campaignstart {mid}")
    if not r.get("ok"): raise SystemExit(str(r))
    t0 = time.time()
    while time.time() - t0 < 240:
        try:
            if a.cmd("continue").get("ok"): break
        except Exception: a = Driver(47811, timeout=60)
        time.sleep(2)
    for _ in range(15):
        if a.cmd("status").get("timeScale", 0) > 0: break
        time.sleep(2)
    else: a.cmd("timecmd 3")
    return a, patient(47812, ingame, 420)


def files(c):
    r = {}
    for p in glob.glob(PROF + c + "/**/*", recursive=True):
        if os.path.isfile(p) and not p.endswith((".log", ".sav", ".save")) and os.path.getsize(p) < 3e6 and "Player" not in p:
            try: r[os.path.relpath(p, PROF + c)] = hashlib.sha256(open(p, "rb").read()).hexdigest()[:10]
            except OSError: pass
    return r


def trig(d):
    t = d.cmd("triggers"); return t.get("n"), t.get("list", ""), t.get("quests", ""), t.get("targets", "")


def cmp(a, b):
    ta, tb = trig(a), trig(b); sa, sb = set(ta[1].split()), set(tb[1].split())
    return {"triggers host/guest": (ta[0], tb[0]), "only host": sorted(sa - sb)[:6], "only guest": sorted(sb - sa)[:6], "quests equal": ta[2] == tb[2], "quests": (ta[2][:200], tb[2][:200]), "targets equal": ta[3] == tb[3], "targets": (ta[3][:200], tb[3][:200])}


def act(a, b):
    """the host's game kills enemies (health 0) and enemy buildings: object triggers must fire"""
    n = 0
    for e in a.cmd("find Enemy 500").get("ids", "").split():
        c = a.cmd(f"comps {e}").get("comps", "")
        if "Health=" in c and "UnitBase" in c and "Dead" not in c: a.cmd(f"set {e} Health currentHealth -5"); n += 1
        if n >= 60: break
    k = 0
    for e in a.cmd("find BuildingBase 600").get("ids", "").split():
        c = a.cmd(f"comps {e}").get("comps", "")
        if "Components.Enemy=" in c and "Health=" in c: a.cmd(f"set {e} Health currentHealth -5"); k += 1
        if k >= 6: break
    return n, k


if __name__ == "__main__":
    mode, args = sys.argv[1], sys.argv[2:]
    if mode in ("join", "act"):
        for m in args:
            r = {"id": m, "mode": mode}; t = time.time()
            try:
                a, b = start(int(m)); time.sleep(10); r["joined"] = True; r["units"] = (units(a), units(b)); r["start"] = cmp(a, b)
                if mode == "act":
                    r["killed"] = act(a, b); time.sleep(20); r["after kill"] = cmp(a, b); r["units after"] = (units(a), units(b))
                a.cmd("timecmd 5"); time.sleep(60); a.cmd("timecmd 3"); time.sleep(4); r["end"] = cmp(a, b); r["units end"] = (units(a), units(b))
                r["host story"], r["guest story"] = story(a), story(b)
                for d, n in ((a, "host"), (b, "guest")): d.cmd(f"shot D:/coop-test/dinao/logs/camp2_{m}_{n}.png")
                time.sleep(1.5); r["alive"] = bool(alive(a)) and bool(alive(b))
            except BaseException as e: r["problem"] = repr(e)[:250]
            r["errors"] = errs(A)[:4] + errs(B)[:4]; r["took"] = round(time.time() - t)
            open(OUT, "a", encoding="utf-8").write(json.dumps(r) + "\n")
            print(json.dumps({k: v for k, v in r.items() if "story" not in k})[:1500], flush=True)
    else:
        r = {"mode": "win", "id": args[0]}
        a, b = start(int(args[0])); time.sleep(10); fa, fb = files("A"), files("B")
        print("win", a.cmd("endmission win"), flush=True); time.sleep(14)
        for d, n in ((a, "host"), (b, "guest")): d.cmd(f"shot D:/coop-test/dinao/logs/campwin_{n}.png")
        time.sleep(2); ga, gb = files("A"), files("B")
        print("story host", story(a)[-5:], "guest", story(b)[-5:])
        print("files changed host", [k for k in ga if fa.get(k) != ga[k]], "guest", [k for k in gb if fb.get(k) != gb[k]], flush=True)
        print("scenes", a.cmd("status"), b.cmd("status"))
        print("host to menu", a.cmd("tomenu")); a = patient(47811, lambda s: s.get("scene") == "MainMenu", 150)
        for _ in range(30):
            if a.cmd("saves").get("ok"): break
            time.sleep(2)
        time.sleep(3)
        for d, n in ((a, "host"),): d.cmd(f"shot D:/coop-test/dinao/logs/campmenu_{n}.png")
        print("next", a.cmd(f"campaignstart {args[1]}")); t0 = time.time()
        while time.time() - t0 < 240:
            try:
                if a.cmd("continue").get("ok"): break
            except Exception: a = Driver(47811, timeout=60)
            time.sleep(2)
        for _ in range(12):
            if a.cmd("status").get("timeScale", 0) > 0: break
            time.sleep(2)
        else: a.cmd("timecmd 3")
        try: b = patient(47812, ingame, 300); time.sleep(12); print("guest in the next mission", units(a), "|", units(b), cmp(a, b)["triggers host/guest"])
        except SystemExit as e: print("guest did not come along:", e)
        print("errors", errs(A)[:4], errs(B)[:4])
