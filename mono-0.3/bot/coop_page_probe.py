"""0.3.5 co-op page. A starts without co-op arguments (main menu, role Off), B starts as TCP guest without a host.
Buttons are pressed by label through the driver's test hook (bots cannot click IMGUI). Never presses EINLADEN
(that would send a real Steam invite)."""
import subprocess, time
from common import until
from drv import wait_port

OUT = "D:/coop-test/dinao/logs"
LA = "D:/coop-test/dinao/A/BepInEx/dinao_coop.log"
def ps(cmd):
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", cmd], capture_output=True, text=True)
    return (r.stdout + r.stderr).strip()
def ui(d, line): return d.cmd("coopui " + line).get("result", "")
RAW = {}
def btns(d):
    time.sleep(.6); raw = ui(d, "buttons").split("|"); RAW[id(d)] = raw
    return [x for x in raw if not x.startswith(("version:", "notice:"))]
def press(d, label): ui(d, "press " + label); time.sleep(1.2)
def log(s): return [l.strip()[19:] for l in open(LA, encoding="utf-8", errors="replace") if s in l]

ps(r"& 'D:\coop-test\dinao\stop-tests.ps1'"); time.sleep(4)
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy A")
ps(r"& 'D:\coop-test\dinao\start-test.ps1' -Copy B -Extra '-coop','guest'")
a, b = wait_port(47811, 180), wait_port(47812, 180)
for d in (a, b): until(d, lambda s: s.get("scene") == "MainMenu", 150, "main menu")
time.sleep(5)
res = {}
bs = btns(a); print("A menu:", bs)
res["entry button"] = bs == ["CO-OP"]
res["version label"] = "version:0.3.10 (fertig vor Unity 6.7 Update)" in RAW[id(a)]
press(a, "CO-OP")
bs = btns(a); print("A page:", bs)
res["page open"] = {"SPIEL HOSTEN", "AKTUALISIEREN", "EINFÜGEN", "VERBINDEN", "ZURÜCK"} <= set(bs)
a.cmd(f"shot {OUT}/page_off.png"); time.sleep(1)
press(a, "ZURÜCK")
res["back closes"] = btns(a) == ["CO-OP"]
ui(a, "page"); time.sleep(.5)
press(a, "SPIEL HOSTEN")
st = ui(a, "state"); print("A state:", st)
res["host started"] = "role=Host" in st
bs = btns(a); print("A host page:", bs)
res["host view"] = {"CODE KOPIEREN", "WEITER ZUM SPIEL", "ZURÜCK"} <= set(bs) and "SPIEL HOSTEN" not in bs
a.cmd(f"shot {OUT}/page_host.png"); time.sleep(1)
press(a, "WEITER ZUM SPIEL")
res["continue closes"] = btns(a) == ["CO-OP-SEITE"]
press(a, "GIBTSNICHT")
res["unknown label logged"] = len(log('no button "GIBTSNICHT"')) == 1
bs = btns(b); print("B menu:", bs, ui(b, "state"))
ui(b, "page")
bs = btns(b); print("B page:", bs)
res["guest view"] = bs == ["ZURÜCK"]
b.cmd(f"shot {OUT}/page_guest.png"); time.sleep(1)
print("font:", (log("co-op page font") or ["-"])[0][:300])
errs = [l for l in log("CoopMenu") if "rror" in l or "xception" in l]
res["no errors"] = not errs
if errs: print(errs[:3])
for k, v in res.items(): print(("PASS " if v else "FAIL ") + k)
print(f"{'PASS' if all(res.values()) else 'FAIL'} {sum(res.values())}/{len(res)}")
