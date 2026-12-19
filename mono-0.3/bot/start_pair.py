"""Start host A and guest B (local TCP), load a save on A, wait until B joined. Import: a, b = start()."""
import subprocess, sys, time
from common import boot, until
from drv import wait_port

def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()

def start(save="test 1"):
    ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
    import os
    off = os.environ.get("DINAO_COOP_OFF", "")
    pre = f"$env:DINAO_COOP_OFF='{off}'; " if off else ""
    ps(pre + r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A -Extra '-coop','host'")
    xb = os.environ.get("EXTRA_B", "")
    ps(pre + r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'" + (f",'{xb}'" if xb else ""))
    a = boot(47811, save)
    b = wait_port(47812, 180)
    until(b, lambda s: s.get("scene") == "GameWorld" and s.get("timeScale", 0) > 0, 300, "guest in game", every=3)
    time.sleep(8)
    return a, b

if __name__ == "__main__":
    start(sys.argv[1] if len(sys.argv) > 1 else "test 1"); print("pair running")
