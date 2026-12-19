import time, sys
from start_pair import start
a, b = start()
print(b.cmd("breakchild 6"))
time.sleep(5)
try: print("guest alive", b.cmd("status").get("scene"), {k: b.cmd("childcheck")[k] for k in ("dead", "nolink")})
except Exception as ex: print("guest gone", type(ex).__name__)
