"""#17: host and guest play, the host quits to the main menu and starts a NEW game (endless map); the guest must
follow into the new game (save transfer) with equal units. Then once more (second new game)."""
import sys, time
from start_pair import start
from common import until, guest_log
from sync_check import check
a, b = start()
ok = True
for n, mission in enumerate(("endless:" + (sys.argv[1] if len(sys.argv) > 1 else "-9"),) * 2):
    print(f"round {n + 1}: host quits to menu")
    a.cmd("tomenu")
    until(a, lambda s: s.get("scene") == "MainMenu", 120, "host in main menu")
    for _ in range(30):
        if a.cmd("saves").get("ok"): break
        time.sleep(2)
    r = a.cmd(f"endless {mission.split(':')[1]}"); print("host starts", r)
    for _ in range(90):
        if a.cmd("continue").get("ok"): break
        time.sleep(2)
    for _ in range(10):
        if a.cmd("status").get("timeScale", 0) > 0: break
        time.sleep(2)
    else:
        a.cmd("timecmd 3")
    try:
        until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 240, "guest in the new game", every=3)
    except SystemExit as e:
        print(e); ok = False; break
    time.sleep(15)
    good, line, _ = check(a, b, f"round {n + 1}")
    print(line); ok &= good
errs = [l.strip()[:160] for p in ("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", guest_log()) for l in open(p, encoding="utf-8", errors="replace") if "ERROR" in l]
print("errors:", len(errs), errs[:2]); print("PASS" if ok and not errs else "FAIL")
