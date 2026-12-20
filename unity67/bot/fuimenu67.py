"""0.4.1 feature table, group UI, main menu without a partner (copy A alone, role Off): rows 19 21 22 23.
Usage: fuimenu67.py [ver=X]   (solo run; X = the version the line must start with, e.g. ver=0.4.1)
Checks the CO-OP button and version line under the main menu panel, opens the co-op page with the button (the mod's
own test press, the same Btn() a click goes through), checks the not-connected host and join texts, the name line,
and closes it with ZURÜCK. Never presses SPIEL HOSTEN, AKTUALISIEREN, BEITRETEN, EINFÜGEN or VERBINDEN.
Steam and friend names are never printed. Output "[#row name] PASS|FAIL|INFO ...", end "==== N pass / M fail"."""
import re
import sys
import time

from drv import wait_port
from pair67 import call

EXPECT_VER = next((s[4:] for s in sys.argv[1:] if s.startswith("ver=")), "")
LOG = "D:/coop-test/dinao-u67/A-rel/BepInEx/LogOutput.log"  # role Off: the mod writes only the BepInEx log
results = []
ME = ""


def res(row, name, ok, info=""):
    ok = None if ok is None else bool(ok)
    results.append(ok)
    print(f"[#{row} {name}] {'PASS' if ok is True else 'FAIL' if ok is False else 'INFO'} {info}".rstrip(), flush=True)


def safe(t):
    t = str(t)
    if ME:
        t = t.replace(ME, "<name>")
    return re.sub(r"\d{8,}", "<id>", t).replace("\n", "\\n")


def c(cmd):
    r = call(d, cmd)
    if r.get("dead"):
        raise SystemExit(f"copy A not answering on '{cmd.split()[0]}' -> end")
    return r


def mark():
    try:
        with open(LOG, "rb") as f:
            f.seek(0, 2)
            return f.tell()
    except OSError:
        return 0


def since(m, pat):
    try:
        with open(LOG, "rb") as f:
            f.seek(m)
            return [l for l in f.read().decode("utf-8", errors="replace").splitlines() if re.search(pat, l)]
    except OSError:
        return []


def wait_until(fn, timeout, every=0.3):
    end = time.time() + timeout
    while True:
        v = fn()
        if v or time.time() >= end:
            return v
        time.sleep(every)


def texts():
    time.sleep(0.4)
    return [l["t"] for l in c("uirec get").get("labels", [])]


def done():
    np = sum(1 for r in results if r is True)
    nf = sum(1 for r in results if r is False)
    print(f"==== {np} pass / {nf} fail", flush=True)
    sys.exit(0 if nf == 0 else 1)


d = wait_port(47811, 300)
ok = wait_until(lambda: c("status").get("scene") == "MainMenu" and not c("status").get("loading"), 240, 2)
res(0, "main menu reached", ok, str({k: c("status").get(k) for k in ("scene", "loading")}))
if not ok:
    done()
time.sleep(4)
r = c("uirec on")
res(0, "label recorder on", r.get("ok"), r.get("error", ""))
m = c("uimenu")
ME = m.get("me") or c("uinet").get("me", "")  # uinet needs a game world; uimenu has it in the menu too
if m.get("role") != "Off":
    res(19, "role Off in a solo run", None, f"role {m.get('role')}: this bot needs copy A without a co-op role")
    done()
label = m.get("label", "")
drawn = m.get("drawn", "").split("|")
tx = texts()
verok = bool(re.search(r"\d+\.\d+\.\d+", label)) and (not EXPECT_VER or label.startswith(EXPECT_VER))
res(23, "version line 'Co-op <Plugin.Label>' under the panel", ("version:" + label) in drawn and ("Co-op " + label) in tx and verok,
    f"label '{label}'" + (f", want {EXPECT_VER}" if EXPECT_VER else ""))
res(19, "CO-OP button drawn (no partner)", "CO-OP" in drawn and "CO-OP-SEITE" not in drawn, f"buttons {[x for x in drawn if x.isupper()]}")
mm = mark()
c("coopui press CO-OP")
pg = wait_until(lambda: c("uimenu").get("page"), 3)
# LogOutput.log is flushed late: wait for the line instead of reading once
res(19, "CO-OP opens the co-op page", bool(pg) and bool(wait_until(lambda: since(mm, r"co-op page opened"), 6)))
if not pg:
    done()
time.sleep(0.8)
tx = texts()
btn = c("uimenu").get("drawn", "").split("|")
res(22, "name line 'Dein Name' <name> '(dein Steam-Name)'", "Dein Name" in tx and "(dein Steam-Name)" in tx and bool(ME) and ME in tx,
    f"name set {bool(ME)}, name matches {bool(ME) and ME in tx}")
res(23, "version line on the page", ("Co-op " + label) in tx)
host_txt = "Du spielst das Spiel, dein Freund steuert dieselbe Siedlung mit. Verbindung über Steam, kein Port-Freischalten nötig."
res(20, "host section (not connected): 'Spiel hosten', explanation, SPIEL HOSTEN button", "Spiel hosten" in tx and host_txt in tx and "SPIEL HOSTEN" in btn,
    f"explanation {host_txt in tx}, button {'SPIEL HOSTEN' in btn}")
need = ["Beitreten", "Steam-Freunde, die gerade DINAO spielen. Wer hostet, steht oben.", "Code des Hosts eingeben oder einfügen:"]
miss = [x for x in need if x not in tx]
bmiss = [x for x in ("AKTUALISIEREN", "EINFÜGEN", "VERBINDEN", "ZURÜCK") if x not in btn]
res(21, "join section (not connected): friend list text, AKTUALISIEREN, code field, EINFÜGEN, VERBINDEN", not miss and not bmiss,
    f"missing texts {miss}, missing buttons {bmiss}")
res(20, "no host-only lines while not hosting", not any(t.startswith("Dein Code: ") for t in tx) and "WEITER ZUM SPIEL" not in btn)
mm = mark()
c("coopui press ZURÜCK")
cl = wait_until(lambda: not c("uimenu").get("page"), 3)
res(19, "ZURÜCK closes the page", bool(cl) and bool(wait_until(lambda: since(mm, r"co-op page closed"), 6)))
# 0.4.1: Esc closes the page (through Inp.GetKeyDown, the mod's virtual key in this test) and only the page: the
# EventSystem (the game's UI cancel = MainMenu.OnCancel) stays off for that press, the main menu panel stays as it is
mm = mark()
c("coopui press CO-OP")
pg = wait_until(lambda: c("uimenu").get("page"), 3)
if pg:
    # the mark for the Esc lines goes after the flushed "opened" line of this second opening
    wait_until(lambda: since(mm, r"co-op page opened"), 6)
    time.sleep(0.5)
    mm = mark()
    c("vin on")
    c("vin key down Escape")
    cl = wait_until(lambda: not c("uimenu").get("page"), 3, 0.1)
    c("vin key up Escape")
    c("vin off")
    time.sleep(1.0)
    wait_until(lambda: since(mm, r"co-op page closed"), 6)
    time.sleep(1.5)
    lines = since(mm, r"co-op page: Esc|co-op page closed|co-op page opened")
    um = c("uimenu")
    st = c("status")
    res(19, "Esc closes the co-op page", bool(cl) and any("co-op page: Esc" in l for l in lines), f"lines {[l[-40:] for l in lines]}")
    res(19, "one Esc closes only the page (closed once, not reopened, menu entry back, EventSystem free again)",
        sum("co-op page closed" in l for l in lines) == 1 and not any("opened" in l for l in lines) and not um.get("page")
        and "CO-OP" in um.get("drawn", "").split("|") and "menublock=False" in um.get("state", "")
        and st.get("scene") == "MainMenu", f"lines {[l[-30:] for l in lines]}, menu {um.get('drawn','')[:60]}, state {um.get('state','')[:80]}, scene {st.get('scene')}")
else:
    res(19, "Esc closes the co-op page", False, "page did not open again")
c("uirec off")
done()
