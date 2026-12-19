"""#25 (0.3.8, I): after the host finishes a guest-placed house, no "being built" bar may stay on the guest.
Based on test_construction.py. Construction stage on the guest: the guest places a house; while the host builds it the guest's copy must carry
InConstruction + the host's progress, and lose them when the host finishes. Screenshots of the guest site.
Local TCP, A = host, B = guest (joined by save transfer). Short output."""
import subprocess, sys, time
from common import boot, until, guest_log
from drv import wait_port

OUT = "D:/coop-test/dinao/logs"
import atexit
def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()

ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a = boot(47811, sys.argv[1] if len(sys.argv) > 1 else "test 1")
b = wait_port(47812, 180)
until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in game", every=3)
time.sleep(8)
def ids(d): return set(d.cmd("find BuildingBase 3000")["ids"].split())
ba, bb = ids(a), ids(b)
for sx, sy in [(620, 350), (680, 350), (620, 300), (560, 350), (700, 420), (540, 420)]:
    b.cmd("cmd ConstructionSelectCommand param 91"); time.sleep(0.6)
    b.cmd(f"mouse {sx} {sy}"); time.sleep(0.4)
    b.click(0, sx, sy); time.sleep(1.5)
    b.click(1, sx, sy); time.sleep(1.5)
    if ids(a) - ba: break
b.cmd("virtual off"); time.sleep(2)
na, nb = list(ids(a) - ba), list(ids(b) - bb)
if not na or not nb: raise SystemExit(f"FAIL: house not placed (host {na}, guest {nb})")
ha, hb = na[0], nb[0]
def state(d, e):
    c = d.cmd(f"comps {e}").get("comps", "")
    p = d.cmd(f"get {e} Progress").get("value", "-") if "RawComponents.Progress=" in c else "-"
    return ("InConstruction" in c, p.strip())
s0 = (state(a, ha), state(b, hb)); print("placed:  host", s0[0], "guest", s0[1])
b.cmd(f"shot {OUT}/construction_guest_start.png")
a.cmd("timecmd 5")  # fast forward until the host finished it
done = None
for _ in range(90):
    time.sleep(2)
    sa, sb = state(a, ha), state(b, hb)
    if not sa[0]: done = (sa, sb); break
    mid = (sa, sb)
    if sa[1] != "Value=0;" and "fills" not in globals():
        def fills(d): return sorted(set(d.cmd(f"get {i} Fillable")["value"].strip() for i in d.cmd("find Fillable 200")["ids"].split()) - {"Value=1;"})
        print("part fill while building: host", fills(a), "guest", fills(b))
        b.cmd(f"shot {OUT}/construction_guest_mid.png"); a.cmd(f"shot {OUT}/construction_host_mid.png")
time.sleep(2); sb = state(b, hb)
a.cmd("timecmd 3")
print("midway:  host", mid[0], "guest", mid[1])
print("finished: host", done[0] if done else "not finished", "guest", sb)
time.sleep(4)
b.cmd(f"shot {OUT}/bars038_guest_done.png")
cb = b.cmd(f"comps {hb}").get("comps", "")
raw = b.cmd(f"get {hb} ProgressBarReference") if "ProgressBarReference" in cb else {}
print("guest house bar ref:", raw)
import re
show = None
m = re.search(r"\((\d+:\d+)\)", str(raw.get("value", "")))
if m:
    bid = m.group(1)
    show = b.cmd(f"get {bid} BarShowState"); print("guest bar show state:", show)
    # the "sometimes stays" case: the guest's bar comes back after the one record; the mod must hide it again
    b.cmd(f"set {bid} BarShowState Value 1"); time.sleep(3)
    again = b.cmd(f"get {bid} BarShowState"); print("forced on, 3 s later:", again)
    show = show if "Value=0;" in again.get("value", "").replace(" ", "") else again
hid = [l.strip()[19:160] for l in open(guest_log(), encoding="utf-8", errors="replace") if "hidden: the host has none" in l]
print("guest hide lines:", len(hid), hid[-2:])
barok = (not raw) or (show is not None and "Value=0;" in show.get("value", "").replace(" ", ""))
print("bar gone on guest:", barok)
errs = [l.strip()[:160] for p in ("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
ok = barok and s0[1][0] and mid[1][0] and done is not None and not sb[0] and not errs
print("errors:", len(errs), errs[:2]); print("PASS" if ok else "FAIL")
