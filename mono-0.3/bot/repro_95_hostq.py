"""Variant: only the HOST runs a probe query before spawning gravediggers; the guest is not queried."""
import sys, time, subprocess
from start_pair import start
a, b = start()
pid = a.cmd("prefabs 95")["prefabs"].split()[0].split("(")[0]
if len(sys.argv) > 1: print("host query", sys.argv[1], str(a.cmd(sys.argv[1]))[:60])
a.cmd(f"spawn {pid} 40 0 130"); time.sleep(12)
r = subprocess.run(["powershell", "-NoProfile", "-Command", "Get-Process | Where-Object { $_.Path -like 'D:\coop-test\dinao\B\DinaoQA*' } | Measure-Object | Select-Object -ExpandProperty Count"], capture_output=True, text=True)
print("guest processes:", r.stdout.strip())
