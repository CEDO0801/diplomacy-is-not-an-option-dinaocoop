"""Shared helpers for the 0.4.1 session/campaign bots (fsession67, fsesscamp67, fsessmenu67, fsessoff67).
Result lines: [#<row> <name>] PASS|FAIL|INFO <details>; summary: ==== N pass / M fail. Logs are read from the test copies
A and B only (D:/coop-test/dinao-u67/<copy>/BepInEx). Test copies only (ports 47811/47812)."""
import os
import re
import sys
import time

from pair67 import call, st

ROOT = "D:/coop-test/dinao-u67"
# DINAO_PAIR=2 (run-fpair-rel.ps1 -Pair 2): logs of the second pair C-rel/D-rel under the names A/B
PAIR = {"A": "C", "B": "D"} if os.environ.get("DINAO_PAIR") == "2" else {}
FILES = {"coop": "dinao_coop.log", "out": "LogOutput.log", "dog": "dinao_watchdog.log"}
results = []


def res(row, name, ok, info=""):
    results.append((row, name, ok, info))
    word = "PASS" if ok is True else "FAIL" if ok is False else "INFO"
    print(f"[#{row} {name}] {word} {info}"[:600], flush=True)
    return ok


def finish(extra=""):
    npass = sum(1 for r in results if r[2] is True)
    nfail = sum(1 for r in results if r[2] is False)
    if extra:
        print(extra)
    for row, name, ok, info in results:
        if ok is False:
            print(f"   FAILED #{row} {name}: {info}"[:300])
    print(f"==== {npass} pass / {nfail} fail", flush=True)
    sys.exit(0 if nfail == 0 else 1)


def until(cond, secs, step=1.0):
    end = time.time() + secs
    while True:
        v = cond()
        if v:
            return v
        if time.time() >= end:
            return None
        time.sleep(step)


def lines(copy, kind="coop"):
    try:
        with open(f"{ROOT}/{PAIR.get(copy, copy)}-rel/BepInEx/{FILES[kind]}", encoding="utf-8", errors="replace") as f:
            return [ln.rstrip("\n") for ln in f]
    except OSError:
        return []


class Mark:
    """Line counts of the logs at a point in time; since() returns only lines written after it."""

    def __init__(self):
        self.n = {(c, k): len(lines(c, k)) for c in ("A", "B") for k in FILES}

    def since(self, copy, pat, kind="coop"):
        return [ln for ln in lines(copy, kind)[self.n[(copy, kind)]:] if re.search(pat, ln)]

    def wait(self, copy, pat, secs, kind="coop"):
        return until(lambda: self.since(copy, pat, kind), secs) or []


def dead(*ds):
    """True (after FAIL lines) if a copy stopped answering."""
    gone = [n for n, d in ds if call(d, "ping").get("dead")]
    for n in gone:
        res("0", f"copy {n} alive", False, "probe socket closed (crash or quit)")
    return bool(gone)


def ss(d):
    return call(d, "sessstate")


def clock(d):
    return call(d, "sessiontime").get("t") or 0


def ingame(d):
    s = st(d)
    return s.get("scene") == "GameWorld" and not s.get("loading") and (s.get("timeScale") or 0) > 0


def both_in_game(a, b, secs=300, mission=None):
    """Host and guest in GameWorld with running clocks; presses continue on loading screens, unpauses a new game."""
    end = time.time() + secs
    i = 0
    while time.time() < end:
        if i % 5 == 0:
            call(a, "continue")
            if call(a, "cutscene state").get("inPlay"):
                call(a, "cutscene skip")
            if st(a).get("scene") == "GameWorld" and clock(a) < 1:
                call(a, "timecmd 3")
            if call(a, "mpanel").get("flag"):
                call(a, "mpanel toggle")
        call(b, "continue")
        if ingame(a) and ingame(b):
            if mission is None or call(b, "missionid").get("id") == mission:
                return True
        if call(a, "ping").get("dead") or call(b, "ping").get("dead"):
            return False
        i += 1
        time.sleep(3)
    return False


def menus(a, b, secs=240):
    return until(lambda: st(a).get("scene") == "MainMenu" and st(b).get("scene") == "MainMenu"
                 and call(a, "saves").get("ok") and call(b, "saves").get("ok"), secs, 2)


def save_names(d):
    return [x.strip() for x in str(call(d, "saves").get("saves", "")).split("|") if x.strip()]
