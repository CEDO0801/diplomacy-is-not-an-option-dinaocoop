"""Host instantiates gravediggers (95); the guest is NOT queried at all; afterwards check its process + log."""
import time, subprocess
from start_pair import start
a, b = start()
pid = a.cmd("prefabs 95")["prefabs"].split()[0].split("(")[0]
a.cmd(f"spawn {pid} 40 0 130"); time.sleep(15)
r = subprocess.run(["powershell", "-NoProfile", "-Command", "Get-Process | Where-Object { $_.Path -like 'D:\coop-test\dinao\B\*' } | Select-Object -ExpandProperty Responding"], capture_output=True, text=True)
print("guest process responding:", r.stdout.strip())
print("guest log tail:", open("D:/coop-test/dinao/B/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace").readlines()[-1][:120])
