"""0.4.1 step 4 diagnosis (no box): copy A alone on the owner's Steam, started as guest to an unused Steam ID
(account number above every assigned one). Checks whether real Steam callbacks reach the mod:
  - steamsim loopback: socket pair on this PC through the transport's receive path
  - the guest's session to the unused ID must end with a SessionFailed callback ("steam transport: session failed")
Prints 'DIAG <name> PASS|FAIL' lines. Test copy only, nothing in the box."""
import re
import time

from drv import wait_port
from pair67 import call, st

LOG_A = r"D:\coop-test\dinao-u67\A-rel\BepInEx\dinao_coop.log"


def log():
    try:
        with open(LOG_A, "rb") as h:
            return h.read().decode("utf-8", errors="replace")
    except OSError:
        return ""


def mask(s):
    return re.sub(r"\d{17}", "<id>", s)


a = wait_port(47811, 300)
t0 = time.time()
while time.time() - t0 < 240:
    s = st(a)
    if s.get("scene") == "MainMenu":
        break
    time.sleep(3)
print("A:", mask(str(st(a)))[:200])
time.sleep(5)
r = call(a, "steamsim loopback")
print("DIAG loopback", "PASS" if r.get("ok") and "broken" not in str(r).lower() else "FAIL", mask(str(r))[:400])
print("status:", mask(str(call(a, "steamsim status")))[:300])
t1 = time.time()
failed = None
while time.time() - t1 < 150:
    m = re.search(r"steam transport: session failed[^\r\n]*", log())
    if m:
        failed = m.group(0)
        break
    time.sleep(3)
print("DIAG sessionfailed-callback", "PASS" if failed else "FAIL",
      mask(failed) if failed else f"no 'session failed' line in {int(time.time() - t1)} s")
for l in log().splitlines():
    if re.search(r"steam|join:", l) and "STACK" not in l:
        print("  A>", mask(l)[:200])
