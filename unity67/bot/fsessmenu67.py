"""0.4.1 co-op page in the main menu: join by code (#16) and the friend lists drawn without a friend (#14/#15 partial).
Run: run-fpair.ps1 -Bot fsessmenu67.py -RoleB off -BotArg x
A = host (-coop host), B = a copy WITHOUT co-op role (as a player before joining; the code field is drawn only then).
The button presses go through the page's own IMGUI buttons (sesspress sets the page's test hook: the next repaint
counts that button as clicked; the press runs the button's real code). Typing is not possible (the text field takes
real keys only), so the code reaches the field through the EINFÜGEN button and the clipboard, as a player pastes it.
Never a valid Steam id: VERBINDEN is only pressed with an invalid code (a valid one would start a real Steam join).
The owner's clipboard is saved first and restored at the end (and by the mod 20 s after the last change at the
latest); its content and the Steam id are never printed. Friend names are never printed (only button counts)."""
import sys
import time

from drv import wait_port
from fsesslib67 import call, dead, finish, res, ss, st, until

a = wait_port(47811, 300)
b = wait_port(47812, 300)
ok = until(lambda: st(a).get("scene") == "MainMenu" and st(b).get("scene") == "MainMenu"
           and call(a, "saves").get("ok") and call(b, "saves").get("ok"), 240, 2)
res("16", "both in the main menu", bool(ok), f"A {st(a)} B {st(b)}")
if not ok:
    dead(("A", a), ("B", b))
    finish()
time.sleep(6)
sa, sb = ss(a), ss(b)
print("roles:", sa.get("role"), sb.get("role"))
if sb.get("role") != "Off" or sa.get("role") != "Host":
    res("16", "A host, B without role (run-fpair -RoleB off)", False, f"A {sa.get('role')} B {sb.get('role')}")
    finish()


def buttons(d):
    return [x for x in str(call(d, "coopui buttons").get("result", "")).split("|") if x]


def status(d):
    return ss(d).get("status", "")


try:
    # ---------------------------------------------------------------- host: CODE KOPIEREN
    print("A page:", call(a, "coopui page"))
    time.sleep(2)
    ba = buttons(a)
    print("A buttons:", sorted(set(ba)))
    res("16", "host page draws CODE KOPIEREN", "CODE KOPIEREN" in ba)
    call(a, "sessclip save")
    call(a, "sessclip set sess-not-a-code")
    before = call(a, "sessclip mycode")
    r = call(a, "sesspress copy")
    time.sleep(2)
    after = call(a, "sessclip mycode")
    stat = status(a)
    known = after.get("codeKnown")
    res("16", "copy sets 'Code kopiert. Schick ihn deinem Freund.'", stat == "Code kopiert. Schick ihn deinem Freund.", f"press {r.get('ok')}, status '{stat}'")
    if known:
        res("16", "clipboard holds the host's code after the copy (not before)", before.get("same") is False and after.get("same") is True,
            f"before {before.get('same')} after {after.get('same')}")
    else:
        res("16", "clipboard check", None, "this copy knows no Steam id (Steam not running?): code empty, not checked")
    print("A clip restore:", call(a, "sessclip restore"))
    # #14 partial: the invite list with nobody online (names never printed)
    inv = sum(1 for x in ba if x == "EINLADEN")
    res("14", "invite list drawn (EINLADEN buttons = friends online)", None,
        f"{inv} invite buttons; 0 means the page shows 'Kein Steam-Freund online.' (label, not recorded); real invite = human test")

    # ---------------------------------------------------------------- B (no role): paste, connect with a bad code
    print("B openjoin:", call(b, "coopui openjoin"))
    time.sleep(3)
    bb = buttons(b)
    print("B buttons:", sorted(set(x for x in bb if x != "BEITRETEN")))
    res("16", "join page draws EINFÜGEN and VERBINDEN", "EINFÜGEN" in bb and "VERBINDEN" in bb)
    nj = sum(1 for x in bb if x == "BEITRETEN")
    res("15", "friend list drawn (BEITRETEN buttons = friends in DINAO)", "AKTUALISIEREN" in bb if bb else False,
        f"{nj} join buttons; 0 means the page shows the 'Kein Steam-Freund spielt gerade DINAO' label; real join = human test")
    call(b, "sesscode set")
    s0 = status(b)
    call(b, "sessclip save")
    call(b, "sessclip set 12345abc")
    c0 = call(b, "sesscode").get("code")
    call(b, "sesspress paste")
    time.sleep(2)
    c1 = call(b, "sesscode").get("code")
    res("16", "EINFÜGEN puts the clipboard into the code field", c0 != "12345abc" and c1 == "12345abc", f"before '{c0}' after '{c1}'")
    r = call(b, "sesspress connect")
    time.sleep(2)
    s1 = status(b)
    sb = ss(b)
    res("16", "VERBINDEN with a bad code: 'Ungültiger Code.'", s0 != "Ungültiger Code." and s1 == "Ungültiger Code.", f"press {r.get('ok')}, status '{s0}' -> '{s1}'")
    res("16", "bad code starts nothing (role Off, not connected)", sb.get("role") == "Off" and sb.get("connected") is False, f"{sb.get('role')} {sb.get('connected')}")
    # a number below the Steam id range is refused too
    call(b, "sessclip set 76561")
    call(b, "sesspress paste")
    time.sleep(2)
    c2 = call(b, "sesscode").get("code")
    call(b, "sesspress connect")
    time.sleep(2)
    sb = ss(b)
    res("16", "a short number is refused as well", c2 == "76561" and sb.get("status") == "Ungültiger Code." and sb.get("role") == "Off",
        f"code '{c2}' status '{sb.get('status')}' role {sb.get('role')}")
    res("16", "join with a valid code (real Steam join)", None, "human test: needs the friend's real code")
finally:
    for d in (a, b):
        if not call(d, "ping").get("dead"):
            print("clip restore:", call(d, "sessclip restore"), "page close:", call(d, "coopui close"))
            call(d, "sesscode set")
dead(("A", a), ("B", b))
finish()
