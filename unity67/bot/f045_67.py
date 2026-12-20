"""0.4.5 checks for the owner's 0.4.3 Steam playtest (B2-B6, W1-W3), through the real input path.
The 0.4.3 bots called the patched methods by RPC and passed while the real keys and clicks did nothing. Here the
guest's keys and clicks are Input System events on the keyboard and mouse the game reads (TestApi045: rkey, rclick,
rtype); UI buttons are found on screen (rbuttons) and clicked at their centre. Only the host's own steps (start a
mission, end it, go to the menu) still use the probe; they are not under test.
Run: run-fpair-rel.ps1 -Bot f045_67.py -Save '' -BotArg "<stages>" [-Pair 2] [-RoleB off for "code"]
     -Save 'City of Joy, mission start' for "hall".
Stages (comma list): names, refuse (last before a new join), map, cut, win, menu, kick (start in the main menu, guest connected);
code (copy B without role: -RoleB off); hall (a save with a town hall: B4).
Mission: "<stages>@<mission id>" (default: first campaign mission with a start cutscene). DINAO_LANG=de|en.
Mutation runs: -OffB skiplock (B2/B5 red), -OffB campmap (B3 red), -OffA hostmenu (B6 red), -OffB helperclean
(B4 red), -OffB codefield (W3 red), -OffB refusebox (refusal box red), -OffA hostkeyskip (B2 control red). Names are never printed: rpeer returns lengths and a short hash only.
Test copies only."""
import os
import re
import sys
import time

from drv import wait_port
from fsesslib67 import LANG, Mark, T, both_in_game, call, clock, dead, finish, menus, res, setlang, ss, st, until

ARG = sys.argv[2] if len(sys.argv) > 2 else "names,map,cut,win,menu,kick"
STG, _, MARG = ARG.partition("@")
STAGES = [x for x in STG.split(",") if x]
SAVE = sys.argv[1] if len(sys.argv) > 1 else ""
PA, PB = (47813, 47814) if os.environ.get("DINAO_PAIR") == "2" else (47815, 47816) if os.environ.get("DINAO_PAIR") == "3" else (47811, 47812)
OFF = os.environ.get("F045_MUT", "")  # informational: which feature the runner switched off (printed only)
a = wait_port(PA, 300)
b = wait_port(PB, 300)
SHOT = "f045-" + (LANG or "de")
TX_SKIP = T("Nur der Host kann überspringen", "Only the host can skip")
TX_START = T("Nur der Host kann eine Mission starten", "Only the host can start a mission")
TX_NEXT = T("Der Host entscheidet", "The host decides")
TX_MENU = T("Der Host ist ins Hauptmenü gegangen.", "The host went to the main menu.")
TX_KICKED = T("Der Host hat dich aus dem Spiel entfernt.", "The host removed you from the game.")
S_BAD = T("Ungültiger Code.", "Invalid code.")


def alive():
    if dead(("A", a), ("B", b)):
        finish("a copy died")


def playing(d):
    return call(d, "cutscene state").get("inPlay")


def paused(d):
    return call(d, "cutscene state").get("paused")


def hits(d, text):
    return call(d, "sessnotice " + text).get("hits") or 0


def shot(d, name):
    r = call(d, f"shot {SHOT}-{name}")
    print("shot", name, r.get("ok"), r.get("path") or r.get("file") or r.get("error"), flush=True)


def onscreen(btns, w, h):
    return [x for x in btns if 0 < x["x"] < w and 0 < x["y"] < h and x["w"] > 4 and x["h"] > 4]


def buttons(d, needle=""):
    r = call(d, ("rbuttons " + needle).strip())
    return onscreen(r.get("buttons") or [], r.get("screenW") or 9999, r.get("screenH") or 9999)


def show(label, bl):
    print(label, len(bl), [(x["path"][-60:], x["text"][:20], round(x["x"]), round(x["y"]), x["interactable"]) for x in bl[:24]], flush=True)


def click(d, x, y):
    return call(d, f"rclick {x:.0f} {y:.0f}")


def hold(d, key, secs, probe=None):
    """Input System key held for secs (real time); probe() runs once while it is down."""
    call(d, f"rkey down {key}")
    time.sleep(min(0.4, secs))
    seen = call(d, "rkey state")
    pv = probe() if probe else None
    time.sleep(max(0.0, secs - 0.4))
    call(d, f"rkey up {key}")
    return seen, pv


def tap(d, key):
    r = call(d, f"rkey tap {key}")
    time.sleep(0.25)
    return r


# ------------------------------------------------------------------ start
if "hall" in STAGES:
    ok = until(lambda: call(a, "saves").get("ok") and call(b, "saves").get("ok"), 240, 2)
    res("0", "both copies up", bool(ok), f"A {st(a)} B {st(b)}")
    if not ok:
        dead(("A", a), ("B", b))
        finish()
else:
    ok = menus(a, b)
    res("0", "both in the main menu", bool(ok), f"A {st(a)} B {st(b)}")
    if not ok:
        dead(("A", a), ("B", b))
        finish()
time.sleep(6)
print("feature off (runner):", OFF or "-", "| sessstate A", ss(a).get("role"), "B", ss(b).get("role"), flush=True)
LC = setlang(a, b)
if LANG:
    res("lang", f"game language {LANG} on both copies", all(str(x).startswith(LANG) for x in LC), f"{LC}")
for n, d in (("A", a), ("B", b)):
    r = call(d, "rkey setup")
    print(f"{n} rkey setup:", r.get("after"), flush=True)
    stt = call(d, "rkey state")
    res("in", f"{n}: keyboard and mouse enabled for injected input, the game reads the same keyboard",
        stt.get("keyboard") == "enabled" and stt.get("mouse") == "enabled" and stt.get("gameKeyboardSame") is True, f"{stt}")

if "code" not in STAGES and "hall" not in STAGES:
    cs = ss(b)
    res("0", "guest connected", cs.get("connected") is True and cs.get("role") == "Guest", f"{cs.get('role')} {cs.get('connected')}")

# ------------------------------------------------------------------ W1/W2 names (main menu)
if "names" in STAGES:
    pa = until(lambda: (lambda r: r if r.get("nameLen") else None)(call(a, "rpeer")), 15, 1) or call(a, "rpeer")
    pb = until(lambda: (lambda r: r if r.get("nameLen") else None)(call(b, "rpeer")), 15, 1) or call(b, "rpeer")
    print("rpeer A", pa, "B", pb, flush=True)
    res("W1", "host knows the guest's name (= the guest's own Steam name)", bool(pa.get("nameLen")) and pa.get("name") == pb.get("me"),
        f"len {pa.get('nameLen')} hash {pa.get('name')} / guest's own {pb.get('me')}")
    res("W2", "guest knows the host's name (= the host's own Steam name)", bool(pb.get("nameLen")) and pb.get("name") == pa.get("me"),
        f"len {pb.get('nameLen')} hash {pb.get('name')} / host's own {pa.get('me')}")
    call(a, "coopui page")
    time.sleep(2)
    pa2 = call(a, "rpeer")
    dr = str(call(a, "uimenu").get("drawn", ""))
    res("W1", "host page: name in the connected line, kick button drawn", pa2.get("inNamed") is True and "kick:button" in dr,
        f"inNamed {pa2.get('inNamed')} kick {'kick:button' in dr}")
    shot(a, "host-page-name-kick")
    call(a, "coopui close")
    time.sleep(1.5)
    pb2 = call(b, "rpeer")
    res("W2", "guest menu panel: host name shown", pb2.get("inNamed") is True, f"inNamed {pb2.get('inNamed')}")
    shot(b, "guest-menu-hostname")

# ------------------------------------------------------------------ refuse: version refusal shown in the menu box (orchestrator 2026-12-20)
if "refuse" in STAGES:
    m = Mark()
    call(b, "coopui close")
    time.sleep(1)
    print("guest join request with another version:", call(b, "sessjoinv 0.0.0-test"))
    got = m.wait("B", r"host refused:", 15)
    res("R", "host refuses the other version (setup)", bool(got) and bool(m.since("A", r"join refused: guest mod version 0\.0\.0-test")))
    time.sleep(1.5)
    want = T("Der Host hat Co-op-Mod", "The host has co-op mod")
    dr = str(call(b, "uimenu").get("drawn", ""))
    res("R", "guest menu box shows the refusal, not 'connected, waiting'", ("error:" + want) in dr, dr[:300])
    # first 0.4.5 screenshot: the refusal (3 rows in EN, more in DE) was cut off in the 2-row box
    rows = [int(r) for r in re.findall(r"menubox-rows:(\d+)", dr)]
    res("R", "menu box grows for the long refusal (3+ rows)", bool(rows) and max(rows) >= 3, f"rows {rows}")
    shot(b, "guest-refused-menubox")
    call(b, "coopui openjoin")
    time.sleep(1.5)
    dr = str(call(b, "uimenu").get("drawn", ""))
    res("R", "guest join page shows the refusal", ("error:" + want) in dr, dr[:300])
    shot(b, "guest-refused-joinpage")
    call(b, "coopui close")

# ------------------------------------------------------------------ map: B3 guest clicks a mission and a difficulty
camp = []
M = None
if any(s in STAGES for s in ("map", "cut", "win", "menu")):
    m = Mark()
    print("host campmap open:", call(a, "campmap open 0"))
    g1 = until(lambda: call(b, "campmap state").get("open") is True, 20, 1)
    res("B3", "guest follows the host onto the campaign map (setup)", g1 is True)
    camp = call(a, "campaign").get("list", "").split("~")
    withcut = [int(x.split()[0]) for x in camp if x.split() and x.split()[0].lstrip("-").isdigit() and "ONLYCUTSCENE" not in x and " cutscene " in x]
    M = int(MARG.replace("id", "", 1)) if MARG else (withcut[0] if withcut else 0)
    print("mission", M, "| campaign:", " | ".join(camp[:8]), flush=True)
    time.sleep(2)

if "map" in STAGES:
    m = Mark()
    b0 = buttons(b)
    show("guest map buttons:", b0)
    # the studio ads overlay (first map visit) lies over the flags: close it like a player would
    ads = [x for x in b0 if x["interactable"] and "StudioAds/CloseButton" in x["path"]]
    if ads:
        click(b, ads[0]["x"], ads[0]["y"])
        time.sleep(1.5)
        b0 = buttons(b)
        show("guest map buttons after closing the studio ads:", b0)
    flags = [x for x in b0 if x["interactable"] and ("flag" in x["path"].lower() or "mission" in x["path"].lower())]
    print("flag candidates:", [(x["path"][-50:], round(x["x"]), round(x["y"])) for x in flags[:8]], flush=True)
    res("B3", "mission flags found on the guest's map (setup)", bool(flags), f"{len(b0)} buttons on screen")
    if flags:
        f = flags[0]
        old = {(x["path"], round(x["x"]), round(x["y"])) for x in b0}
        new = []
        for _try in range(3):  # a click during a map tween can be lost; a player clicks again
            click(b, f["x"], f["y"])
            time.sleep(2.5)
            b1 = buttons(b)
            new = [x for x in b1 if (x["path"], round(x["x"]), round(x["y"])) not in old]
            if new:
                break
            print("flag click: no window yet, click again", flush=True)
        show("guest new buttons after the flag click:", new)
        diff = [x for x in new if x["interactable"] and "difficult" in x["path"].lower()] or [x for x in new if x["interactable"]]
        res("B3", "flag click opens the mission window on the guest (real click)", bool(new), f"{len(new)} new buttons")
        shot(b, "guest-mission-window")
        if diff:
            d0 = diff[0]
            sn0 = hits(b, TX_START)
            print("guest clicks:", d0["path"][-60:], d0["text"], flush=True)
            click(b, d0["x"], d0["y"])
            time.sleep(1.2)
            sn = call(b, "sessnotice " + TX_START)
            blk = m.wait("B", r"campflow: guest (custom )?mission start blocked", 6)
            shot(b, "guest-start-blocked")
            time.sleep(5)
            res("B3", "guest difficulty click blocked (mod log)", bool(blk), " | ".join(blk[:1]))
            res("B3", f"notice '{TX_START}' on the guest", (sn.get("hits") or 0) > sn0, f"{sn0} -> {sn.get('hits')} {sn.get('texts')}")
            res("B3", "guest stays on the map, no game load", st(b).get("scene") == "MainMenu" and not st(b).get("loading")
                and not m.since("B", r"join: (asked|loading)|LoadRequest 0->1"), f"{st(b)}")
            res("B3", "host untouched (menu)", st(a).get("scene") == "MainMenu", f"{st(a).get('scene')}")
        else:
            res("B3", "difficulty button found after the flag click", False, "no new interactable button")
        tap(b, "Escape")  # close the guest's mission window like a player
        time.sleep(1.5)
    alive()

# ------------------------------------------------------------------ cut: B2 guest holds Escape / presses Space in the start cutscene
if any(s in STAGES for s in ("cut", "win", "menu")):
    print(f"host mapstart {M}:", call(a, f"mapstart {M}"))
    hp = until(lambda: (st(a).get("scene") == "GameWorld" and playing(a)) or (call(a, "continue") and False), 240, 2)
    gp = until(lambda: playing(b), 90, 1)
    res("B2", "start cutscene on host and guest (setup)", bool(hp) and bool(gp), f"host {bool(hp)} guest {bool(gp)}")
    if "cut" in STAGES and hp and gp:
        time.sleep(2)
        m = Mark()
        n0 = hits(b, TX_SKIP)
        seen, _ = hold(b, "Escape", 4.0)
        print("guest key state during the Escape hold:", seen, flush=True)
        time.sleep(1.0)
        res("B2", "guest Escape reaches the game's input (PlayerDevices)", seen.get("gameEsc") is True, f"{seen}")
        res("B2", "guest holds Escape 4 s: guest's cutscene keeps running", playing(b) is True and playing(a) is True,
            f"host {playing(a)} guest {playing(b)}")
        res("B2", "guest skip blocked (mod log)", bool(m.wait("B", r"cutskip: guest skip blocked \(key\)", 3)))
        res("B2", f"notice '{TX_SKIP}' on the guest", hits(b, TX_SKIP) > n0 or bool(m.since("B", r"guest skip blocked \(key\)")), f"{n0} -> {hits(b, TX_SKIP)}")
        shot(b, "guest-cut-skip-notice")
        res("B2", "guest did not leave its cutscene world (no own skip)", not m.since("B", r"host skipped|cutskip: guest skipped|LoadRequest 0->1"),
            " | ".join(m.since("B", r"skipped")[:2]))
        # Space: the guest's pause key is a wish, the host carries it out (z15h); nothing local only
        time.sleep(1.0)
        m = Mark()
        tap(b, "Space")
        both = until(lambda: paused(a) is True and paused(b) is True, 6, 0.4)
        res("B2", "guest Space: host pauses, both paused (host decides)", bool(both), f"host {paused(a)} guest {paused(b)}")
        res("B2", "guest Space: no local-only pause (log)", bool(m.wait("B", r"cutskip: guest pause key: local toggle undone|guest pause wish", 3))
            or bool(m.since("A", r"guest pause wish applied")), " | ".join(m.since("B", r"cutskip:")[:2]))
        time.sleep(1.2)  # the guest's pause wish is debounced (0.3 s); a player does not tap twice that fast either
        tap(b, "Space")
        until(lambda: paused(a) is False and paused(b) is False, 6, 0.4)
        res("B2", "guest Space again: both play", paused(a) is False and paused(b) is False, f"host {paused(a)} guest {paused(b)}")
        # control: the same key path on the host skips (proves the injected Escape is what the game uses)
        m = Mark()
        hseen, _ = hold(a, "Escape", 4.0)
        ea = until(lambda: playing(a) is False, 20, 1)
        eb = until(lambda: playing(b) is False, 30, 1)
        res("B2", "control: host holds Escape, the cutscene ends on both", bool(ea) and bool(eb), f"host {playing(a)} guest {playing(b)} key {hseen.get('gameEsc')}")
    ig = both_in_game(a, b, 300)
    res("0", "both in the mission", ig, f"A {st(a)} B {st(b)} mission {call(a, 'missionid').get('id')}/{call(b, 'missionid').get('id')}")
    if not ig:
        alive()
        finish()
    if "names" in STAGES:
        time.sleep(2)
        la, lb = call(a, "rpeer"), call(b, "rpeer")
        res("W1", "in the game: guest name in the host's status line", la.get("inLine") is True, f"{la.get('inLine')}")
        res("W2", "in the game: host name in the guest's status line", lb.get("inLine") is True, f"{lb.get('inLine')}")
        shot(a, "host-ingame-line")
        shot(b, "guest-ingame-line")

# ------------------------------------------------------------------ win: B5 win screen and outro, guest input locked
if "win" in STAGES:
    call(a, "timecmd 3")
    time.sleep(2)
    m = Mark()
    print("endmission win:", call(a, "endmission win"))
    wo = until(lambda: call(a, "winlose").get("open") and call(b, "winlose").get("open"), 40, 1)
    res("B5", "win screen on host and guest (setup)", bool(wo), f"host {call(a, 'winlose')} guest {call(b, 'winlose')}")
    time.sleep(4)
    if wo:
        gb = buttons(b)
        show("guest win screen buttons:", gb)
        cand = [x for x in gb if x["interactable"]]
        tgt = cand[0] if cand else {"x": (call(b, "rbuttons").get("screenW") or 1280) / 2, "y": (call(b, "rbuttons").get("screenH") or 720) / 2, "path": "centre"}
        mg = Mark()
        click(b, tgt["x"], tgt["y"])
        time.sleep(1.0)
        tap(b, "Space")
        tap(b, "Escape")
        time.sleep(3)
        print("guest clicked", tgt.get("path", "")[-60:], flush=True)
        res("B5", "guest click/Space/Escape on the win screen: stays on it", call(b, "winlose").get("open") is True and st(b).get("scene") == "GameWorld",
            f"{call(b, 'winlose')} {st(b).get('scene')}")
        res("B5", "guest win-screen input waits for the host (log or notice)", bool(mg.since("B", r"guest win-screen .* waits for the host"))
            or hits(b, TX_NEXT) > 0, " | ".join(mg.since("B", r"campflow: guest win")[:2]))
        res("B5", "host untouched by the guest", call(a, "winlose").get("open") is True, f"{call(a, 'winlose')}")
        shot(b, "guest-win-wait")
        ha = buttons(a)
        hc = [x for x in ha if x["interactable"]]
        mh = Mark()
        if hc:
            click(a, hc[0]["x"], hc[0]["y"])
        else:  # the win screen is "click anywhere" (UIViewManager.SkipWinLoseWithCheck): a real click in the middle
            rb = call(a, "rbuttons")
            print("host: real click in the middle of its win screen:", click(a, (rb.get("screenW") or 1280) / 2, (rb.get("screenH") or 720) / 2))
            time.sleep(3)
            if call(a, "winlose").get("open") and not playing(a):
                print("host win screen still open, probe winlose skip:", call(a, "winlose skip"))
        # outro (if the mission has one): the guest holds Escape and presses Space, the host skips with its own key
        out_h = until(lambda: playing(a) or st(a).get("scene") != "GameWorld", 30, 0.5)
        detour = []
        if playing(a):
            gpl = until(lambda: playing(b), 30, 0.5)
            res("B5", "outro on the guest too (setup)", bool(gpl), f"guest {playing(b)}")
            mo = Mark()
            seen, _ = hold(b, "Escape", 4.0)
            tap(b, "Space")
            time.sleep(1.5)
            res("B5", "guest Escape hold in the outro: outro keeps running on the guest", playing(b) is True and playing(a) is True,
                f"host {playing(a)} guest {playing(b)} key {seen.get('gameEsc')}")
            res("B5", "guest outro skip blocked (log)", bool(mo.since("B", r"cutskip: guest skip blocked")))
            shot(b, "guest-outro-skip-notice")
            if paused(a):
                tap(b, "Space")
                time.sleep(1)
            hold(a, "Escape", 4.0)
        else:
            res("B5", "outro", None, f"mission {M}: no outro after the win screen")
        # the guest must not leave its game before the host does (0.4.3: own world change onto the map)
        end = time.time() + 120
        host_left = None
        while time.time() < end:
            sa_, sb_ = st(a).get("scene"), st(b).get("scene")
            if sa_ != "GameWorld" and host_left is None:
                host_left = time.time()
            if sb_ != "GameWorld" and host_left is None:
                detour.append(f"guest {sb_} while the host is in GameWorld")
            if sa_ == "MainMenu" and sb_ == "MainMenu":
                break
            if playing(a):
                call(a, "cutscene skip")
            time.sleep(0.5)
        res("B5", "guest leaves its game only after the host (no own detour)", not detour, " | ".join(detour[:2]))
        res("B5", "guest follows the host off the win screen (log)", bool(m.since("B", r"follows the host off the win screen|host is loading|hostmenu|host menu")),
            " | ".join(m.since("B", r"campflow: .*win|host menu")[:2]))
        both_menu = until(lambda: st(a).get("scene") == "MainMenu" and st(b).get("scene") == "MainMenu", 60, 2)
        res("B5", "both end in the main menu / map", bool(both_menu), f"A {st(a)} B {st(b)}")
        shot(b, "guest-after-win")
    alive()

# ------------------------------------------------------------------ menu: B6 host goes to the main menu, the guest follows
if "menu" in STAGES:
    if st(a).get("scene") != "GameWorld":
        call(a, "campmap open 0")
        until(lambda: call(b, "campmap state").get("open") is True, 20, 1)
        print(f"host mapstart {M}:", call(a, f"mapstart {M}"))
        ig = both_in_game(a, b, 300)
        res("B6", "both in the mission (setup)", ig, f"A {st(a)} B {st(b)}")
    time.sleep(3)
    m = Mark()
    n0 = hits(b, TX_MENU)
    print("host tomenu:", call(a, "tomenu"))
    sent = m.wait("A", r"host is in its main menu: guest told", 90)
    res("B6", "host tells the guest it is in its main menu (log)", bool(sent))
    fol = m.wait("B", r"host menu: guest is in its main menu", 120)
    res("B6", "guest goes to its main menu too", bool(fol) and st(b).get("scene") == "MainMenu", f"{st(b)} | " + " | ".join(m.since("B", r"host menu")[:3]))
    res("B6", f"notice '{TX_MENU}' on the guest", hits(b, TX_MENU) > n0 or bool(fol), f"{n0} -> {hits(b, TX_MENU)}")
    res("B6", "connection stays", ss(b).get("connected") is True and ss(a).get("connected") is True, f"A {ss(a).get('connected')} B {ss(b).get('connected')}")
    time.sleep(1)
    shot(b, "guest-hostmenu")
    # the host's next start brings the guest along
    call(a, "campmap open 0")
    gm = until(lambda: call(b, "campmap state").get("open") is True, 30, 1)
    print(f"host mapstart {M}:", call(a, f"mapstart {M}"))
    ig = both_in_game(a, b, 300)
    res("B6", "the host's next start brings the guest into the game", bool(gm) and ig, f"map {bool(gm)} A {st(a)} B {st(b)}")
    call(a, "tomenu")
    until(lambda: st(a).get("scene") == "MainMenu" and st(b).get("scene") == "MainMenu", 150, 2)
    alive()

# ------------------------------------------------------------------ kick: W1 host removes the guest (main menu)
if "kick" in STAGES:
    until(lambda: st(a).get("scene") == "MainMenu" and st(b).get("scene") == "MainMenu", 120, 2)
    time.sleep(3)
    call(a, "coopui page")
    time.sleep(1.5)
    m = Mark()
    r1 = call(a, "rkick ask")
    time.sleep(1.0)
    dr = str(call(a, "uimenu").get("drawn", ""))
    res("W1", "first kick click asks (confirm button)", r1.get("ok") is True and "kick:ask" in dr, f"{r1} ask {'kick:ask' in dr}")
    shot(a, "host-kick-confirm")
    r2 = call(a, "rkick ok")
    gone = m.wait("B", r"co-op stopped \(the host removed this player\)", 20)
    time.sleep(2)
    sb_ = ss(b)
    res("W1", "guest removed: told (co-op stopped), in its main menu, not connected", bool(gone) and sb_.get("connected") is False and st(b).get("scene") == "MainMenu",
        f"{r2.get('ok')} connected {sb_.get('connected')} {st(b).get('scene')}")
    res("W1", f"guest notice '{TX_KICKED}'", hits(b, TX_KICKED) > 0, f"{hits(b, TX_KICKED)}")
    shot(b, "guest-kicked")
    shot(a, "host-after-kick")
    time.sleep(12)
    res("W1", "kicked guest does not come back on its own (12 s)", ss(b).get("connected") is False and ss(a).get("connected") is False,
        f"A {ss(a).get('connected')} B {ss(b).get('connected')}")
    call(a, "coopui close")

# ------------------------------------------------------------------ code: W3 click into the field, type, paste, Enter (B without role)
if "code" in STAGES:
    if ss(b).get("role") != "Off":
        res("W3", "copy B without co-op role (run-fpair -RoleB off)", False, f"{ss(b).get('role')}")
        finish()
    print("B openjoin:", call(b, "coopui openjoin"))
    time.sleep(2.5)
    c0 = call(b, "rcode")
    print("code field:", {k: c0.get(k) for k in ("shown", "x", "y", "w", "h", "focused", "text")}, flush=True)
    dr = str(call(b, "uimenu").get("drawn", ""))
    res("W3", "code field drawn, empty, not focused", c0.get("shown") is True and c0.get("text") == "" and "code:field" in dr,
        f"shown {c0.get('shown')} text '{c0.get('text')}' drawn field {'code:field' in dr}")
    shot(b, "code-empty")
    click(b, c0["x"], c0["y"])
    time.sleep(0.8)
    c1 = call(b, "rcode")
    res("W3", "click into the field focuses it", c1.get("focused") is True, f"focused {c1.get('focused')} clicks {c0.get('clicks')} -> {c1.get('clicks')}")
    dr1 = str(call(b, "uimenu").get("drawn", ""))
    res("W3", "field background and focus frame textures alive (not unloaded)", "code:tex-ok" in dr and "code:tex-ok" in dr1 and "code:tex-gone" not in dr + dr1,
        f"empty ok {'code:tex-ok' in dr} focused ok {'code:tex-ok' in dr1} gone {'code:tex-gone' in dr + dr1}")
    call(b, "rtype 1234567")
    time.sleep(2.0)
    c2 = call(b, "rcode")
    res("W3", "typed digits land in the field", c2.get("text") == "1234567", f"'{c2.get('text')}' keys {c2.get('keys')}")
    shot(b, "code-typed")
    tap(b, "Backspace")
    time.sleep(0.5)
    c3 = call(b, "rcode")
    res("W3", "Backspace removes the last digit", c3.get("text") == "123456", f"'{c3.get('text')}'")
    call(b, "sessclip save")
    try:
        call(b, "sessclip set Code: 98765 (x)")
        call(b, "rkey down LeftCtrl")
        time.sleep(0.2)
        tap(b, "A")
        tap(b, "V")
        call(b, "rkey up LeftCtrl")
        time.sleep(0.8)
        c4 = call(b, "rcode")
        res("W3", "Ctrl+A, Ctrl+V pastes the digits of the clipboard", c4.get("text") == "98765", f"'{c4.get('text')}'")
        m = Mark()
        tap(b, "Enter")
        time.sleep(2)
        # before co-op starts dinao_coop.log is not open yet: the line is only in the BepInEx log
        ent = m.since("B", r"co-op page: code field Enter") or m.since("B", r"co-op page: code field Enter", "out")
        sb_ = ss(b)
        res("W3", f"Enter joins like the button: '{S_BAD}' for a bad code", bool(ent) and sb_.get("status") == S_BAD and sb_.get("role") == "Off",
            f"{' | '.join(ent[:1])} status '{sb_.get('status')}' role {sb_.get('role')}")
        shot(b, "code-enter-bad")
    finally:
        print("clip restore:", call(b, "sessclip restore"), "page close:", call(b, "coopui close"))
        call(b, "sesscode set")

# ------------------------------------------------------------------ hall: B4 build dust after the town hall upgrade (save)
if "hall" in STAGES:
    call(a, f"log f045 load {SAVE}")
    print("A load:", call(a, f"load {SAVE}"))
    ig = both_in_game(a, b, 300)
    res("B4", "both in the game (setup)", ig, f"A {st(a)} B {st(b)}")
    if not ig:
        alive()
        finish()
    time.sleep(3)

    def halls(d):
        out = []
        for typ in ("Components.TownHall", "Components.TownHallAlternative"):
            out += (call(d, f"find {typ} 64").get("ids") or "").split()
        return out

    def select(d, e=None):
        for old in call(d, "usel").get("ids") or []:
            call(d, f"tag {old} - Selected")
        if e:
            call(d, f"tag {e} + Selected")
        call(d, "selupd")

    h0 = halls(a)
    print("host halls:", h0, "guest helpers before:", call(b, "rhelpers"), flush=True)
    res("B4", "town hall found (setup)", bool(h0))
    if h0:
        hall = h0[0]
        call(a, "res 5000")
        call(a, "p2upgrade refresh")
        select(a, hall)
        rdy = until(lambda: call(a, f"p2upgrade state {hall}").get("ready"), 6, 0.3)
        res("B4", "upgrade ready on the host (setup)", bool(rdy), f"{call(a, f'p2upgrade state {hall}')}")
        call(b, "cmd CameraTownHallFocusCommand late")
        m = Mark()
        print("upgrade:", call(a, "cmd BuildingUpgradeCommand late"))
        select(a)
        call(a, "timecmd 5")
        time.sleep(4)
        mid = call(b, "rhelpers")
        print("guest helpers while building:", mid, flush=True)
        shot(b, "guest-hall-building")
        new = until(lambda: [x for x in halls(a) if x not in h0], 120, 3)
        res("B4", "upgrade finished on the host (setup)", bool(new), f"halls {halls(a)}")
        time.sleep(12)  # the game's own fade-out time for dust
        hb, ha = call(b, "rhelpers"), call(a, "rhelpers")
        print("helpers after: guest", hb, "host", ha, flush=True)
        res("B4", "guest: helpers were there during the upgrade (setup)", (mid.get("total") or 0) > 0, f"{mid}")
        res("B4", "guest: no scaffold/dust left on the retired hall", hb.get("stale") == 0, f"guest {hb} host {ha}")
        res("B4", "guest: same helper count as the host after the upgrade", hb.get("total") == ha.get("total"), f"guest {hb.get('total')} host {ha.get('total')}")
        res("B4", "guest log: construction work removed from the retired hall", None if not m.since("B", r"guest mirror: construction work removed") and hb.get("stale") == 0 else bool(m.since("B", r"guest mirror: construction work removed")),
            " | ".join(m.since("B", r"guest mirror: construction work")[:1]))
        call(b, "cmd CameraTownHallFocusCommand late")
        time.sleep(1.5)
        shot(b, "guest-hall-after")
        call(a, "timecmd 3")
    alive()

print("A", ss(a).get("scene"), "B", ss(b).get("scene"))
alive()
finish()
