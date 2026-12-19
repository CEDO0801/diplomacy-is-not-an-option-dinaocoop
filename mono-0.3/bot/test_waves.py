"""Real-game sync test over Steam: host A starts an endless map and plays at the fastest speed; guest B (Sandboxie box
Steam2, second account) joins from the main menu by save transfer. Live unit checks every few seconds while waves come,
paused (exact) checks every 3 minutes, and at half time the guest is killed and rejoins.
Needs: Steam (owner) and the Steam2 box logged in. Starts and stops both copies itself.
Usage: test_waves.py [map id = -9] [minutes = 12]"""
import re
import subprocess
import sys
import time

from common import boot, until
from drv import wait_port
from sync_check import check, counts

MAP = sys.argv[1] if len(sys.argv) > 1 else "-9"
MINUTES = float(sys.argv[2]) if len(sys.argv) > 2 else 12
REJOIN = (sys.argv[3] if len(sys.argv) > 3 else "rejoin") != "norejoin"
HOST_LOG = r"D:\coop-test\dinao\A\BepInEx\dinao_coop.log"
SANDBOX = r"C:\Program Files\Sandboxie-Plus\Start.exe"
GUEST = [r"D:\coop-test\dinao\B\DinaoQA-B.exe", "-screen-fullscreen", "0", "-screen-width", "1280", "-screen-height", "720",
         "-monitor", "2", "-coop", "guest"]


def ps(cmd):
    # our own test scripts: this PC's execution policy is Restricted, so bypass it for this call only
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return r.stdout + r.stderr


def ps_file(path):
    return ps(f"& '{path}'")


def start_guest(host_id):
    subprocess.Popen([SANDBOX, "/box:Steam2"] + GUEST + ["-coopsteam", host_id])


def kill_guest():
    ps(r"Get-Process | Where-Object { $_.Path -like 'D:\coop-test\dinao\B\*' } | Stop-Process -Force")


def wait_joined(b, what):
    t0 = time.time()
    until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, what, every=3)
    time.sleep(8)  # keyframe + first mirror frames
    return time.time() - t0


ps_file(r"D:\coop-test\dinao\stop-tests.ps1")
time.sleep(4)
print(ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host','-coopnet','steam'").strip(), flush=True)
a = boot(47811, f"endless:{MAP}")
# the bot does not defend: without this the first wave destroyed the castle (quest over) after about 3 minutes
print("fortify own buildings:", a.cmd("fortify 1000000"), flush=True)
host_id = None
for _ in range(30):
    m = re.search(r"steam transport: I am (\d+)", open(HOST_LOG, encoding="utf-8", errors="replace").read())
    if m:
        host_id = m.group(1)
        break
    time.sleep(1)
if not host_id:
    raise SystemExit("host has no Steam id in its log")
start_guest(host_id)
b = wait_port(47812, 180)
print(f"guest joined after {wait_joined(b, 'guest in the host game'):.0f} s", flush=True)

fails, live_n, worst_live, waves = [], 0, 0.0, 0


def run_check(label, exact=False):
    global live_n, worst_live
    if exact:
        a.cmd("timecmd 2")
        time.sleep(2.5)
    ok, line, ca = check(a, b, label, exact)
    if exact:
        a.cmd("timecmd 5")
        if a.cmd("status").get("timeScale", 0) == 0:
            fails.append(f"[{label}] host did not resume (game over?)")
            print(fails[-1], flush=True)
    if not exact:
        live_n += 1
        mx = re.search(r"max ([\d.]+)", line)
        if mx:
            worst_live = max(worst_live, float(mx.group(1)))
    if not ok:
        fails.append(line)
    if exact or not ok:
        print(line, flush=True)
    return counts(ca)


c0 = run_check("start", exact=True)
print("host units at start:", " ".join(f"{k}={v}" for k, v in c0.items() if not k.startswith("projectile")), flush=True)
last_enemy = int(c0.get("enemy", 0))
a.cmd("timecmd 5")
T0 = time.time()
next_pause, rejoined = T0 + 180, False
while time.time() - T0 < MINUTES * 60:
    c = run_check("live")
    if c:
        e = int(c.get("enemy", 0))
        if e > last_enemy + 20:
            waves += 1
            print(f"{(time.time() - T0) / 60:4.1f} min: enemies {last_enemy} -> {e} (wave)", flush=True)
        if e:
            last_enemy = e
    if time.time() >= next_pause:
        run_check(f"paused {(time.time() - T0) / 60:.0f} min", exact=True)
        next_pause = time.time() + 180
    if REJOIN and not rejoined and time.time() - T0 > MINUTES * 30:
        rejoined = True
        print("killing the guest (rejoin over Steam)", flush=True)
        kill_guest()
        time.sleep(8)
        start_guest(host_id)
        b = wait_port(47812, 180)
        print(f"guest rejoined after {wait_joined(b, 'guest rejoin'):.0f} s", flush=True)
        run_check("after rejoin", exact=True)
    time.sleep(4)
run_check("final", exact=True)
a.cmd("timecmd 3")
for side, path in (("host", HOST_LOG),):
    lines = [l.strip() for l in open(path, encoding="utf-8", errors="replace") if "host snapshot:" in l]
    if lines:
        print(f"{side} perf: {lines[-1].split('] ', 1)[-1]}")
print(f"live checks {live_n - sum(1 for f in fails if f.startswith('[live'))}/{live_n} ok, worst live max {worst_live:.3f} m, "
      f"waves seen {waves}, failed checks {len(fails)}")
print("PASS" if not fails else "FAIL")
