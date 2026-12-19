import time, json, re
from start_pair import start
a, b = start("sandbox owner"); a.cmd("res 9000"); time.sleep(2)
L = open(r"D:\Git Hub\coop-anything\coop-anything\local\playtests\dinao\dinao-playtest-0.2.5\logs\dinao_coop.log", encoding="utf-8", errors="replace").read()
msgs = re.findall(r'guest -> host farm: (\{.*\})', L); print(len(msgs))
def prev(): return len(a.cmd("find CurrentBuildingForConstruction 60")["ids"].split())
for m in msgs:
    f0 = a.cmd("find Farm 90").get("count") or 0; fl = a.cmd("find FarmField 90").get("count") or 0
    j = json.loads(m)
    print([(round(p["px"]), round(p["pz"])) for p in j["pts"]])
    print("  cells", a.cmd("cellat " + " ".join(f'{p["px"]} {p["pz"]}' for p in j["pts"]))["cells"])
    print(b.cmd("netsend " + m)); tr = []
    for k in range(20):
        time.sleep(.12); tr.append((prev(), (a.cmd("find FarmField 90").get("count") or 0) - fl))
    time.sleep(2); a.cmd("shot D:/coop-test/dinao/logs/farm_exact.png"); time.sleep(1)
    print("  previews/fields over time", tr, "farms +", (a.cmd("find Farm 90").get("count") or 0) - f0, "left", prev())
