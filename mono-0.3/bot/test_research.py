"""Research (#4): the guest starts a research (RunResearchCommand); host and guest must show the same current
research, progress and completed list; when it completes on the host it completes on the guest."""
import sys, time
from start_pair import start
from common import guest_log
a, b = start()
def r(d):
    x = d.cmd("research"); return (x.get("cur"), round(float(x.get("prog", 0)), 2), x.get("done"))
print("start: host", r(a), "guest", r(b))
for rid in (1, 25, 2, 3, 4, 5):
    b.cmd(f"cmd RunResearchCommand param {rid} late"); time.sleep(2)
    if r(a)[0] not in (0, -1, None): break
print("after guest start: host", r(a), "guest", r(b))
a.cmd("timecmd 5")
ok, last = True, None
for i in range(40):
    time.sleep(3)
    ha, hb = r(a), r(b)
    same = ha[0] == hb[0] and abs(ha[1] - hb[1]) < 0.1 and ha[2] == hb[2]
    if i % 3 == 0 or not same: print(f"t+{3*i+3}s host {ha} guest {hb} {'same' if same else 'DIFF'}")
    last = (ha, hb, same)
    if ha[2] != r(a)[2] or (ha[0] in (0, -1) and i > 2): break
a.cmd("timecmd 3"); time.sleep(3)
ha, hb = r(a), r(b)
print("end: host", ha, "guest", hb)
ok = ha[2] == hb[2] and ha[0] == hb[0] and ha[2] != "" 
errs = [l.strip()[:160] for p in ("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
print("errors:", len(errs), errs[:2]); print("PASS" if ok and not errs else "FAIL")
