"""Playtest 0.3.7 #23/#24: research window pauses BOTH sides, whoever opens it; a research the guest cancels is
cancelled on the host too (not restarted on the guest)."""
import time
from start_pair import start
from common import guest_log
a, b = start()
fails = []
def ts(d): return float(d.cmd("status").get("timeScale", -1))
def rw(d): return d.cmd("status").get("rwin")
def res(d): x = d.cmd("research"); return (x.get("cur"), round(float(x.get("prog", 0)), 3))
def check(name, cond):
    print(("ok   " if cond else "FAIL ") + name)
    if not cond: fails.append(name)

print("start: ts host", ts(a), "guest", ts(b))
for who, d in (("host", a), ("guest", b)):
    d.cmd("act ResearchPanel"); time.sleep(2.5)
    print(f"{who} opened: rwin host {rw(a)} guest {rw(b)}, ts host {ts(a)} guest {ts(b)}")
    check(f"{who} window open -> host paused", ts(a) == 0)
    check(f"{who} window open -> guest paused", ts(b) == 0)
    d.cmd("act ResearchPanel"); time.sleep(2.5)
    print(f"{who} closed: rwin host {rw(a)} guest {rw(b)}, ts host {ts(a)} guest {ts(b)}")
    check(f"{who} window closed -> host runs", ts(a) > 0)
    check(f"{who} window closed -> guest runs", ts(b) > 0)

# both open, host closes first: must stay paused until the guest closes too
a.cmd("act ResearchPanel"); time.sleep(1.5); b.cmd("act ResearchPanel"); time.sleep(1.5)
a.cmd("act ResearchPanel"); time.sleep(2.5)
check("guest still open after host closed -> host paused", ts(a) == 0)
b.cmd("act ResearchPanel"); time.sleep(2.5)
check("both closed -> host runs", ts(a) > 0)

# playtest #24: the guest presses play / fast while the HOST has the window open -> both stay paused
a.cmd("act ResearchPanel"); time.sleep(2)
for tc in (3, 5):
    b.cmd(f"timecmd {tc}"); time.sleep(2.5)
    print(f"guest timecmd {tc} while host window open: ts host {ts(a)} guest {ts(b)}")
    check(f"guest speed {tc} during host window -> host stays paused", ts(a) == 0)
    check(f"guest speed {tc} during host window -> guest stays paused", ts(b) == 0)
a.cmd("act ResearchPanel"); time.sleep(2.5)
check("host closed after guest speed presses -> host runs", ts(a) > 0)
check("host closed after guest speed presses -> guest runs", ts(b) > 0)
a.cmd("timecmd 3"); time.sleep(1)

# guest starts a research, then cancels it
for rid in (1, 25, 2, 3, 4, 5):
    b.cmd(f"cmd RunResearchCommand param {rid} late"); time.sleep(2)
    if res(a)[0] not in (0, -1, None): break
print("after guest start: host", res(a), "guest", res(b))
started = res(a)[0] not in (0, -1, None)
check("guest research started on host", started)
if started:
    b.cmd("cmd CloseResearchCommand late"); time.sleep(3)
    h1, g1 = res(a), res(b); time.sleep(4); h2, g2 = res(a), res(b)
    print("after guest cancel: host", h1, h2, "guest", g1, g2)
    check("guest cancel -> host research cleared", h2[0] in (0, -1))
    check("guest cancel -> guest stays cleared", g2[0] in (0, -1))
errs = [l.strip()[:160] for p in ("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
print("errors:", len(errs), errs[:2])
print("PASS" if not fails and not errs else f"FAIL {fails}")
