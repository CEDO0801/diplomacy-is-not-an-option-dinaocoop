"""0.4.1 feature table, group UI (rows 19-30, 32-36, 39-43, 46-48). Pair test: host A + guest B (local TCP, pair67.start).
Usage: fui67.py <save> [stages]   default save "City of Joy, mission start"
stages (comma list, default all, in this order; one run covers all of them):
  status   #24 status line top left in the game ("Co-op: Freund verbunden" / "Co-op: verbunden")
  net      #32-#36 F10 list on host and guest: off/short/details, texts, position, "ms langsam", "keine Antwort"
  ping     #39 #40 ping drawn on the other side (name tag, edge marker, click jumps), minimap ping, both directions
  cursor   #42 partner cursor follows smoothly (no jumps, converges), both directions
  window   #41 no ping display, no partner cursor, no net list and no own ping while a full-screen window is open
  model    #43 partner's building preview has a model (89 91 108 113 146 171), both directions
  drag     #46 Alt + right drag pans with a selection / in build mode, #47 right drag while paused (both sides)
  rmark    #48 Alt + click in the research window marks blue on both, starts nothing
  notice   #26 "Nur der Host kann ..." (guest skip), #31 pause notice if a cutscene runs, #28 branch panel, #30 refusal
  win      #27 guest clicks the win screen: "Der Host entscheidet, wann es weitergeht", host leaves it
  menu     #19-#23 #26 #29 main menu: buttons, host/join texts, name line, version line, notice box, map notice
  lagnet   (only for a run with -LagMs 300) #34 "ms langsam" from real lag, both sides
  ver=X    (token, not a stage) the version line must start with X (e.g. ver=0.4.1)
Output: one line per check "[#<row> <name>] PASS|FAIL|INFO <details>", at the end "==== N pass / M fail".
Test input: "vin" (the mod's virtual mouse/keys), "uicursor" (the ground point under the player's cursor, written into
the game's PlayerInputState before the mod reads it), "uirec" (records the IMGUI labels the mod draws), TestApiUi.cs.
Privacy: Steam names, codes and friend names are never printed (only "name matches" booleans).
Never presses SPIEL HOSTEN, EINLADEN, BEITRETEN, VERBINDEN, CODE KOPIEREN; no join request.
Test copies only (ports 47811/47812, logs under D:/coop-test/dinao-u67/A|B)."""
import math
import re
import sys
import time

from pair67 import call, start

SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"
ALL = "status,net,ping,cursor,window,model,drag,rmark,notice,win,menu"
_arg = [s for s in (sys.argv[2] if len(sys.argv) > 2 and sys.argv[2] not in ("", "x", "all") else ALL).split(",") if s]
EXPECT_VER = next((s[4:] for s in _arg if s.startswith("ver=")), "")
STAGES = [s for s in _arg if not s.startswith("ver=")] or ALL.split(",")
LOGS = {"A": "D:/coop-test/dinao-u67/A-rel/BepInEx/dinao_coop.log", "B": "D:/coop-test/dinao-u67/B-rel/BepInEx/dinao_coop.log"}
HOUSE = 91
MODELS = (89, 91, 108, 113, 171)  # 2026-12-18: 146 is a FarmField (no own button, placed with farm 89); selecting it alone crashes the full version even solo
results = []
ME = {}  # own Steam name per side (compared, never printed)


def res(row, name, ok, info=""):
    ok = True if ok is True else False if ok is False else (bool(ok) if ok is not None else None)
    results.append((row, name, ok))
    word = "PASS" if ok is True else "FAIL" if ok is False else "INFO"
    print(f"[#{row} {name}] {word} {info}".rstrip(), flush=True)


class Dead(Exception):
    pass


def c(d, cmd):
    """call() that ends the run when a copy is gone (the driver socket has a 40 s timeout, so no hang)."""
    r = call(d, cmd)
    if r.get("dead"):
        raise Dead(f"{nm(d)} not answering on '{cmd.split()[0]}': {r.get('error')}")
    return r


def nm(d):
    return "host A" if d is a else "guest B"


def sd(d):
    return "A" if d is a else "B"


def oth(d):
    return b if d is a else a


def safe(t):
    """Text for the report: own names and long numbers (Steam ids, codes) replaced."""
    t = str(t)
    for n in ME.values():
        if n:
            t = t.replace(n, "<name>")
    return re.sub(r"\d{8,}", "<id>", t).replace("\n", "\\n")


# ---------------------------------------------------------------- logs (read from a byte offset, never the whole run)

def mark(side):
    try:
        with open(LOGS[side], "rb") as f:
            f.seek(0, 2)
            return f.tell()
    except OSError:
        return 0


def since(side, m, pat):
    try:
        with open(LOGS[side], "rb") as f:
            f.seek(m)
            txt = f.read().decode("utf-8", errors="replace")
    except OSError:
        return []
    return [l.strip()[19:260] for l in txt.splitlines() if re.search(pat, l)]


def wait_log(side, m, pat, timeout):
    end = time.time() + timeout
    while True:
        hit = since(side, m, pat)
        if hit or time.time() >= end:
            return hit
        time.sleep(0.25)


def wait_until(fn, timeout, every=0.3):
    end = time.time() + timeout
    while True:
        v = fn()
        if v or time.time() >= end:
            return v
        time.sleep(every)


# ---------------------------------------------------------------- small helpers

def xz(s):
    try:
        p = str(s).replace(",", ".").split()
        return float(p[0]), float(p[1])
    except (ValueError, IndexError):
        return None


def dist(p, q):
    if p is None or q is None:
        return 1e9
    return math.hypot(p[0] - q[0], p[1] - q[1])


def fmt(p):
    return f"{p[0]:.2f} {p[1]:.2f}"


def labels(d, needle=""):
    """IMGUI labels of the newest recorded repaint frame (all overlays of the mod)."""
    time.sleep(0.35)
    r = c(d, "uirec get" + (" " + needle if needle else ""))
    return r.get("labels", []) if r.get("ok") else []


def texts(d):
    return [l["t"] for l in labels(d)]


def net(d):
    return c(d, "uinet")


def head_of(ls):
    """The net list heading: "Co-op" in the list's 22 px heading rect (the notice box heading is 26 px * scale)."""
    return next((l for l in ls if l["t"] == "Co-op" and abs(l["h"] - 22) < 0.6), None)


def key(d, k, hold=0.25):
    c(d, f"vin key down {k}")
    time.sleep(hold)
    c(d, f"vin key up {k}")
    time.sleep(0.35)


def click(d, btn=0, hold=0.15):
    c(d, f"vin down {btn}")
    time.sleep(hold)
    c(d, f"vin up {btn}")
    time.sleep(0.25)


def centre_mouse(d):
    u = c(d, "uiping")
    c(d, f"vin mouse {u.get('sw', 800) / 2:.0f} {u.get('sh', 600) / 2:.0f}")
    return u


def alt_click(d):
    c(d, "vin key down LeftAlt")
    time.sleep(0.12)
    click(d)
    c(d, "vin key up LeftAlt")
    time.sleep(0.3)


def cam(d):
    return xz(c(d, "uiping").get("cam"))


def counters(d):
    n = net(d)
    f = lambda s: [int(x) for x in str(s).split(",") if x.strip().lstrip("-").isdigit()] or [0, 0, 0, 0]
    return f(n.get("mine")), f(n.get("theirs"))


def their_ping(d, p, tol=1.5):
    u = c(d, "uiping")
    return [q for q in u.get("pings", []) if not q.get("mine") and dist((q["x"], q["z"]), p) < tol], u


def warned(d, text, within):
    r = c(d, "uinotes")
    return any(w.get("text") == text and w.get("age", 1e9) < within for w in r.get("warnings", []))


def mapmsg(d, text, within):
    r = c(d, "uinotes")
    return any(w.get("text") == text and w.get("age", 1e9) < within for w in r.get("map", []))


def set_mode(d, want):
    """F10 until the net list shows mode want (max 3 presses)."""
    for _ in range(3):
        if net(d).get("mode") == want:
            return True
        key(d, "F10")
    return net(d).get("mode") == want


def scene(d):
    s = c(d, "status")
    return s.get("scene"), s.get("loading")


# build mode (as fbuild67)
def leave_build_mode(d):
    for _ in range(2):
        c(d, "cmd ConstructionCancelCommand late")
        time.sleep(0.4)
    c(d, "ground off")


def select(d, obj):
    c(d, f"cmd ConstructionSelectCommand param {obj}")
    time.sleep(0.8)


def point(d, x, z):
    c(d, f"ground {x:.2f} {z:.2f}")
    if d is a:
        c(d, f"cmd ConstructionMoveCommand pos {x:.2f} {z:.2f} late")
    time.sleep(0.5)
    return c(d, "buildinfo")


def unselect_all(d):
    for i in c(d, "find Selected 100").get("ids", "").split():
        c(d, f"tag {i} - Selected")


def new_ids(d, obj, before):
    r = c(d, f"find BuildingBase 3000 obj {obj} not CurrentBuildingForConstruction")
    return set(r.get("ids", "").split()) - before if r.get("ok") else set()


# ---------------------------------------------------------------- stages

def stage_status():
    for d, want in ((a, "Co-op: Freund verbunden"), (b, "Co-op: verbunden")):
        hit = [l for l in labels(d, "Co-op:") if l["t"].startswith("Co-op:") and abs(l["x"] - 12) < 1 and abs(l["y"] - 8) < 1]
        t = hit[0]["t"] if hit else None
        if d is b and t and t != want and "verloren" not in t:
            res(24, f"status line top left {nm(d)}", None, f"guest status text '{safe(t)}' (not the plain '{want}')")
            continue
        res(24, f"status line top left {nm(d)}", t == want, f"text '{safe(t)}' (want '{want}') at 12,8")


def net_side(d):
    host = d is a
    o = oth(d)
    if not set_mode(d, 0):
        res(32, f"F10 list starts hidden {nm(d)}", False, f"mode {net(d).get('mode')}")
        return
    # 1: short list
    m = mark(sd(d))
    key(d, "F10")
    n = net(d)
    lg = wait_log(sd(d), m, r"net list shown", 2)
    res(32, f"F10 -> short list {nm(d)}", n.get("mode") == 1 and bool(lg), f"mode {n.get('mode')}, log {bool(lg)}")
    ls = labels(d)
    hd = head_of(ls)
    res(34, f"heading 'Co-op' drawn {nm(d)}", hd is not None)
    own = ME[sd(d)] + (" (Host)" if host else "") + "  (du)"
    own_l = [l for l in ls if l["t"].endswith("  (du)")]
    res(34, f"own row '<name>{' (Host)' if host else ''}  (du)' {nm(d)}", any(l["t"] == own for l in own_l),
        f"rows with (du) {len(own_l)}, name matches {any(l['t'] == own for l in own_l)}")
    if hd:
        row = [l for l in ls if abs(l["y"] - (hd["y"] + 42)) < 1 and abs(l["x"] - hd["x"]) < 1]
        msl = [l for l in row if re.match(r"^(\d+ ms( langsam)?|keine Antwort|\.\.\.)$", l["t"])]
        pl = [l for l in row if l not in msl]
        pexp = ME[sd(o)] + ("" if host else " (Host)")
        res(34, f"partner row{'' if host else ' with (Host)'} {nm(d)}", any(l["t"] == pexp for l in pl),
            f"partner name matches {any(l['t'] == pexp for l in pl)}, labels in row {len(row)}")
        mt = msl[0]["t"] if msl else ""
        # 'N ms' below 250 ms, 'N ms langsam' from 250 ms on (a loaded copy can really be that slow at the start)
        okfmt = bool(re.match(r"^\d+ ms( langsam)?$", mt)) and (("langsam" in mt) == (int(mt.split()[0]) >= 250))
        res(34, f"delay 'N ms' {nm(d)}", okfmt,
            f"drawn '{mt}', uinet '{n.get('text')}', rtt {n.get('rtt', -1):.0f}")
        bar, sw = n.get("bar", -1), n.get("sw", 0)
        room = sw - 4 - (bar + 10)
        if bar > 0 and room >= 220:
            ex = (bar + 20, 8)
            res(33, f"list right of the resource bar {nm(d)}", abs(hd["x"] - ex[0]) < 1.5 and abs(hd["y"] - ex[1]) < 1.5,
                f"heading at {hd['x']:.0f},{hd['y']:.0f}, bar ends {bar:.0f}, screen {sw}, want {ex[0]:.0f},{ex[1]}")
        else:
            ex = (sw - 250 - 12 + 10, 16)
            res(33, f"list top right (window too narrow for the bar spot) {nm(d)}", abs(hd["x"] - ex[0]) < 1.5 and abs(hd["y"] - ex[1]) < 1.5,
                f"heading at {hd['x']:.0f},{hd['y']:.0f}, bar ends {bar:.0f}, room {room:.0f} < 220, screen {sw}")
            res(33, f"spot right of the resource bar {nm(d)}", None, "not reached: test window too narrow (needs room >= 220 px right of the bar)")
    # 2: details
    m = mark(sd(d))
    key(d, "F10")
    n = net(d)
    lg = wait_log(sd(d), m, r"net list details", 2)
    res(32, f"F10 -> details {nm(d)}", n.get("mode") == 2 and bool(lg), f"mode {n.get('mode')}, log {bool(lg)}")
    ls = labels(d)
    tx = [l["t"] for l in ls]
    has = lambda p: any(t.startswith(p) for t in tx)
    res(36, f"details 'Minute: Schnitt .. höchste ..' {nm(d)}", any(re.match(r"^Minute: (Schnitt \d+ ms, höchste \d+ ms|\.\.\.)$", t) for t in tx))
    res(36, f"details 'Spitzen über 250 ms: N   Abbrüche: N' {nm(d)}", any(re.match(r"^Spitzen über 250 ms: \d+   Abbrüche: \d+$", t) for t in tx),
        f"spikes {n.get('spikes')} drops {n.get('drops')}")
    res(36, f"details 'Daten: hoch .. KB/s, runter .. KB/s' {nm(d)}", any(re.match(r"^Daten: hoch \d+[.,]\d KB/s, runter \d+[.,]\d KB/s$", t) for t in tx),
        f"up {n.get('up', 0):.1f} down {n.get('down', 0):.1f} KB/s")
    acts = all(x in tx for x in ("Wer hat was", "Bauen", "Ausb.", "Zauber", "Pings", "du"))
    res(36, f"action counters 'Wer hat was' Bauen/Ausb./Zauber/Pings, du + partner {nm(d)}",
        acts and (ME[sd(o)] in tx or "Partner" in tx), f"mine {n.get('mine')} theirs {n.get('theirs')}")
    syn = [t for t in tx if t.startswith("Sync:")]
    okre = r"^Sync: (gleich \(Gast \d+ ms hinter dem Host\)|Gast [\d.,]+ s hinter dem Host|Host-Stau [\d.,]+ s|Gast ohne Host-Daten seit \d+ s|\.\.\.)$"
    res(35, f"sync line {nm(d)}", bool(syn) and bool(re.match(okre, syn[0])), f"'{syn[0] if syn else ''}'")
    res(35, f"sync line 'gleich' while nothing lags {nm(d)}", bool(syn) and syn[0].startswith("Sync: gleich"), f"'{syn[0] if syn else ''}'")
    hd = head_of(ls)
    bar, sw = n.get("bar", -1), n.get("sw", 0)
    room = sw - 4 - (bar + 10)
    ex = (bar + 20, 8) if bar > 0 and room >= 280 else (sw - 300 - 12 + 10, 16)
    res(33, f"details position {nm(d)}", hd is not None and abs(hd["x"] - ex[0]) < 1.5 and abs(hd["y"] - ex[1]) < 1.5,
        f"heading at {hd['x'] if hd else -1:.0f},{hd['y'] if hd else -1:.0f}, want {ex[0]:.0f},{ex[1]}")
    # 0: hidden
    m = mark(sd(d))
    key(d, "F10")
    n = net(d)
    lg = wait_log(sd(d), m, r"net list hidden", 2)
    hd = head_of(labels(d))
    res(32, f"F10 third press hides {nm(d)}", n.get("mode") == 0 and bool(lg) and hd is None, f"mode {n.get('mode')}, log {bool(lg)}, heading drawn {hd is not None}")


def slow(holder, viewer, delay, want_re, label, timeout):
    """holder keeps back its echo answers (uinet delay ms): viewer measures the slow round trip."""
    set_mode(viewer, 1)
    sp0 = net(viewer).get("spikes", 0)
    c(holder, f"uinet delay {delay}")
    t0 = time.time()
    hit = wait_until(lambda: re.match(want_re, net(viewer).get("text", "")), timeout, 0.4)
    took = time.time() - t0
    n = net(viewer)
    drawn = [l["t"] for l in labels(viewer) if re.match(want_re, l["t"])]
    c(holder, "uinet delay 0")
    res(34, f"{label} on {nm(viewer)} ({nm(holder)} answers {delay} ms late)", bool(hit) and bool(drawn),
        f"text '{n.get('text')}' after {took:.1f} s, drawn {bool(drawn)}, rtt {n.get('rtt', -1):.0f}, last {n.get('last', -1):.0f}")
    return sp0


def recover(viewer, sp0, row_name):
    ok = wait_until(lambda: re.match(r"^\d+ ms$", net(viewer).get("text", "")), 45, 0.5)
    n = net(viewer)
    res(34, f"{row_name}: back to 'N ms' on {nm(viewer)}", bool(ok), f"text '{n.get('text')}', spikes {sp0} -> {n.get('spikes')}")
    return n


def stage_net():
    for d in (a, b):
        net_side(d)
    # just under 250 ms: no "langsam" (the threshold check can fail both ways)
    set_mode(b, 1)
    c(a, "uinet delay 170")
    time.sleep(9)
    n = net(b)
    c(a, "uinet delay 0")
    res(34, "under 250 ms: no 'langsam' (A answers 170 ms late)", n.get("rtt", 0) >= 120 and "langsam" not in n.get("text", "x"),
        f"text '{n.get('text')}', rtt {n.get('rtt', -1):.0f}")
    wait_until(lambda: net(b).get("rtt", 999) < 100, 20, 0.5)
    for holder, viewer in ((a, b), (b, a)):
        sp0 = slow(holder, viewer, 400, r"^\d+ ms langsam$", "'N ms langsam' from 250 ms", 20)
        n = recover(viewer, sp0, "after 'langsam'")
        res(36, f"spike counted on {nm(viewer)}", n.get("spikes", 0) > sp0, f"{sp0} -> {n.get('spikes')}")
    for holder, viewer in ((a, b), (b, a)):
        sp0 = slow(holder, viewer, 9000, r"^keine Antwort$", "'keine Antwort' after 4 s without answer", 8.5)
        recover(viewer, sp0, "after 'keine Antwort'")
    for d in (a, b):
        n = net(d)
        res(36, f"no connection drop during the net checks {nm(d)}", n.get("drops", 1) == 0, f"drops {n.get('drops')}")
        set_mode(d, 0)


def stage_lagnet():
    """Run with -LagMs 300: the real round trip is over 250 ms, both lists say 'langsam' (no uinet delay)."""
    for d in (a, b):
        set_mode(d, 1)
        ok = wait_until(lambda: re.match(r"^\d+ ms langsam$", net(d).get("text", "")), 25, 0.5)
        n = net(d)
        drawn = [l["t"] for l in labels(d) if l["t"].endswith("ms langsam")]
        res(34, f"'N ms langsam' under -LagMs 300 on {nm(d)}", bool(ok) and bool(drawn),
            f"text '{n.get('text')}', last rtt {n.get('last', -1):.0f}, drawn {bool(drawn)}")
        set_mode(d, 0)


def ping_dir(src, dst):
    s, t = nm(src), nm(dst)
    centre_mouse(src)
    centre_mouse(dst)
    c(src, "ground off")
    P = cam(dst)
    if P is None:
        res(39, f"ping {s} -> {t}", False, "no camera centre on the receiver")
        return
    mine0, _ = counters(src)
    _, theirs0 = counters(dst)
    al0 = c(dst, "uiping").get("alerts", 0)
    sent_n = 0
    # 1. Alt + click on the ground in the middle of the receiver's view
    mS, mD = mark(sd(src)), mark(sd(dst))
    c(src, f"uicursor {fmt(P)}")
    time.sleep(0.3)
    alt_click(src)
    sent = wait_log(sd(src), mS, r"ping sent", 3)
    got = wait_log(sd(dst), mD, r"ping received", 5)
    sent_n += 1 if sent else 0
    res(39, f"Alt+click ping {s} -> {t} sent and received", bool(sent) and bool(got), f"sent {bool(sent)}, received {bool(got)}")
    time.sleep(0.6)
    hits, u = their_ping(dst, P)
    tags = [l for l in u.get("labels", []) if l["text"].endswith("\n▼")]
    name_ok = any(l["text"] == ME[sd(src)] + "\n▼" for l in tags)
    res(39, f"ping drawn on {t} at the spot ('<name>\\n▼' tag over the rings)", bool(hits) and name_ok and 0 <= u.get("labelAge", -1) < 1.0,
        f"ping in list {bool(hits)}, tag drawn {bool(tags)}, name matches {name_ok}, last draw {u.get('labelAge', -1):.2f} s ago")
    ok_al = wait_until(lambda: c(dst, "uiping").get("alerts", 0) > al0, 3)
    time.sleep(0.4)
    u = c(dst, f"uiping {fmt(P)}")
    ad = u.get("alertDist", -1)
    res(39, f"minimap flashes on {t} for the ping", bool(ok_al) and 0 <= ad < 4,
        f"alerts {al0} -> {u.get('alerts')}, nearest alert {ad:.1f} px from the ping's minimap spot {u.get('pingUi')} (ping {fmt(P)}), recent {u.get('alertsUi')}")
    # 2. off-screen ping: edge marker on the receiver, a click on it moves the camera there
    edge, mk, Q = [], None, None
    sx, sz = (-1 if P[0] > 0 else 1), (-1 if P[1] > 0 else 1)
    for off in ((150 * sx, 0), (0, 150 * sz), (-150 * sx, 0), (0, -150 * sz)):
        Q = (P[0] + off[0], P[1] + off[1])
        time.sleep(0.3)
        mS = mark(sd(src))
        c(src, f"uicursor {fmt(Q)}")
        time.sleep(0.25)
        alt_click(src)
        if wait_log(sd(src), mS, r"ping sent", 2):
            sent_n += 1
        wait_until(lambda: their_ping(dst, Q)[0], 4)
        time.sleep(0.6)
        u = c(dst, "uiping")
        edge = [l for l in u.get("labels", []) if l["text"].endswith("\nPing")]
        mk = u.get("marker")
        if edge and mk:
            break
    ename = any(l["text"].endswith(" " + ME[sd(src)] + "\nPing") for l in edge)
    res(39, f"edge marker '<arrow> <name>\\nPing' on {t} for an off-screen ping", bool(edge) and bool(mk) and ename,
        f"marker {bool(mk)}, name matches {ename}, ping {Q[0] - P[0]:+.0f},{Q[1] - P[1]:+.0f} from the view centre")
    if mk:
        sh = u.get("sh", 600)
        c0 = cam(dst)
        c(dst, f"vin mouse {mk['x'] + mk['w'] / 2:.0f} {sh - (mk['y'] + mk['h'] / 2):.0f}")
        time.sleep(0.2)
        click(dst)
        time.sleep(1.2)
        c1 = cam(dst)
        res(39, f"click on the edge marker moves {t}'s camera to the ping", dist(c1, Q) < 25,
            f"camera {dist(c0, Q):.0f} m -> {dist(c1, Q):.0f} m from the ping")
        centre_mouse(dst)
    else:
        res(39, f"click on the edge marker moves {t}'s camera to the ping", False, "no marker to click")
    # 3. negatives (the checks above can fail): cursor over a window, feature off
    time.sleep(0.4)
    mS = mark(sd(src))
    c(src, f"uicursor {fmt(P)} gui")
    time.sleep(0.25)
    alt_click(src)
    over = wait_log(sd(src), mS, r"ping sent", 1.5)
    res(39, f"no ping while {s}'s cursor is over the game's UI", not over, f"sent {bool(over)}")
    c(src, "feature ping off")
    mS = mark(sd(src))
    c(src, f"uicursor {fmt(P)}")
    time.sleep(0.25)
    alt_click(src)
    off = wait_log(sd(src), mS, r"ping sent", 1.5)
    c(src, "feature ping on")
    res(39, f"no ping with the feature 'ping' off on {s} (mutation)", not off, f"sent {bool(off)}")
    # 4. short middle click pings too
    time.sleep(0.4)
    mS = mark(sd(src))
    click(src, 2, 0.12)
    mid = wait_log(sd(src), mS, r"ping sent", 2)
    sent_n += 1 if mid else 0
    res(39, f"short middle click pings ({s})", bool(mid))
    # 5. minimap ping (#40)
    R = (P[0] + 35, P[1] - 25)
    time.sleep(0.4)
    al0 = c(dst, "uiping").get("alerts", 0)
    mS, mD = mark(sd(src)), mark(sd(dst))
    c(src, f"uicursor {fmt(R)} map")
    time.sleep(0.25)
    alt_click(src)
    sent = wait_log(sd(src), mS, r"ping sent .*\(minimap\)", 3)
    sent_n += 1 if sent else 0
    got = wait_log(sd(dst), mD, r"ping received", 5)
    ok_al = wait_until(lambda: c(dst, "uiping").get("alerts", 0) > al0, 3)
    time.sleep(0.4)
    u = c(dst, f"uiping {fmt(R)}")
    ad = u.get("alertDist", -1)
    res(40, f"minimap click pings ({s}, log '(minimap)')", bool(sent), f"sent {bool(sent)}")
    res(40, f"{t}'s minimap shows {s}'s minimap ping", bool(got) and bool(ok_al) and 0 <= ad < 4 and bool(their_ping(dst, R)[0]),
        f"received {bool(got)}, alerts {al0} -> {u.get('alerts')}, nearest alert {ad:.1f} px from {u.get('pingUi')} (ping {fmt(R)}), recent {u.get('alertsUi')}")
    c(src, "uicursor off")
    # 6. counters (#36 "Pings" column)
    mine1, _ = counters(src)
    ok_t = wait_until(lambda: counters(dst)[1][3] >= theirs0[3] + sent_n, 6, 0.5)
    _, theirs1 = counters(dst)
    res(36, f"ping counter: {s} 'du' and {t} partner column", mine1[3] - mine0[3] == sent_n and bool(ok_t),
        f"sent {sent_n}, {s} mine {mine0[3]} -> {mine1[3]}, {t} theirs {theirs0[3]} -> {theirs1[3]}")


def stage_ping():
    ping_dir(b, a)
    time.sleep(1)
    ping_dir(a, b)


def parse_samples(lst):
    out = []
    for s in lst:
        p = s.split()
        if len(p) < 6 or p[3] == "-":
            continue
        out.append((float(p[0]), float(p[1]), float(p[2]), float(p[3]), float(p[4]), p[5] == "1"))
    return out


def cursor_dir(src, dst):
    s, t = nm(src), nm(dst)
    C = cam(dst)
    if C is None:
        res(42, f"partner cursor {s} on {t}", False, "no camera centre")
        return
    st0 = (C[0] - 9, C[1])
    c(src, f"uicursor {fmt(st0)}")
    time.sleep(1.2)
    c(dst, "uipv track on")
    x = st0[0]
    for i in range(12):
        x = st0[0] + 1.5 * (i + 1)
        c(src, f"uicursor {x:.2f} {st0[1]:.2f}")
        time.sleep(0.08)
    fin = (x, st0[1] + 15)
    c(src, f"uicursor {fmt(fin)}")
    time.sleep(1.6)
    r = c(dst, "uipv track off")
    pv = c(dst, "uipv")
    c(src, "uicursor off")
    sm = parse_samples(r.get("samples", []))
    targets = sorted({(round(q[3], 2), round(q[4], 2)) for q in sm})
    res(42, f"{s}'s cursor arrives on {t} (name tag drawn)", len(sm) >= 15 and all(q[5] for q in sm) and pv.get("name") == ME[sd(src)],
        f"{len(sm)} frames, all drawn {all(q[5] for q in sm) if sm else False}, name matches {pv.get('name') == ME[sd(src)]}")
    res(42, f"{t} gets the movement in steps (>= 8 targets, 10x/s sends)", len(targets) >= 8, f"{len(targets)} different targets")
    bad, worst = 0, 0.0
    dts = [max(q[0] - p[0], 0.0) for p, q in zip(sm, sm[1:])]
    for k, (p, q) in enumerate(zip(sm, sm[1:])):
        # Unity's unscaledDeltaTime is the duration of the frame before: after a hitch the long dt shows up one
        # frame off from the sample times, so the neighbouring intervals count too
        dt = max(dts[max(k - 1, 0):k + 2])
        step = math.hypot(q[1] - p[1], q[2] - p[2])
        gap = max(math.hypot(q[3] - p[1], q[4] - p[2]), math.hypot(p[3] - p[1], p[4] - p[2]))
        allow = gap * (1 - math.exp(-dt * 18)) * 1.6 + 0.3
        if step > allow:
            bad += 1
            worst = max(worst, step - allow)
    back = 0.0
    for p, q in zip(sm, sm[1:]):
        if q[3] < fin[0] - 0.01 or abs(q[4] - fin[1]) > 0.01:  # ramp part (x grows)
            back = max(back, p[1] - q[1])
    res(42, f"{s}'s cursor glides on {t} (no jumps, no going back)", len(sm) >= 2 and bad == 0 and back < 0.2,
        f"steps over the Lerp bound {bad} (worst +{worst:.2f} m), largest step back {back:.2f} m")
    last = sm[-1] if sm else None
    res(42, f"{s}'s cursor converges on {t}", last is not None and math.hypot(last[1] - fin[0], last[2] - fin[1]) < 0.5,
        f"end {last[1]:.2f} {last[2]:.2f}, cursor {fmt(fin)}" if last else "no samples")


def stage_cursor():
    cursor_dir(b, a)
    cursor_dir(a, b)


def window_dir(viewer, pinger):
    v, p = nm(viewer), nm(pinger)
    set_mode(viewer, 1)
    r = c(viewer, "rpanel toggle")
    ok = wait_until(lambda: c(viewer, "rpanel").get("rwin"), 3)
    if not ok:
        res(41, f"research window opens on {v}", False, f"rwin {r.get('rwin')}")
        return
    C = cam(viewer)
    c(viewer, "uipv track on")
    centre_mouse(pinger)
    c(pinger, f"uicursor {fmt(C)}")
    time.sleep(0.3)
    mV = mark(sd(viewer))
    alt_click(pinger)
    got = wait_log(sd(viewer), mV, r"ping received", 5)
    c(pinger, f"uicursor {C[0] + 3:.2f} {C[1]:.2f}")  # keeps the partner cursor fresh
    time.sleep(1.5)
    hits, u = their_ping(viewer, C)
    pv = c(viewer, "uipv")
    sm = parse_samples(c(viewer, "uipv track off").get("samples", []))
    res(41, f"no ping drawn on {v} while the research window is open", bool(got) and bool(hits) and u.get("windowOpen") and u.get("labelAge", 0) > 1.0,
        f"received {bool(got)}, in list {bool(hits)}, window {u.get('windowOpen')}, last ping draw {u.get('labelAge', -1):.1f} s ago")
    res(41, f"no partner cursor on {v} while the window is open", pv.get("latest") and pv.get("tagGate") is False and not any(q[5] for q in sm),
        f"partner data {pv.get('latest')}, age {pv.get('age', -1):.1f} s, frames {len(sm)} drawn {sum(1 for q in sm if q[5])}")
    hd = head_of(labels(viewer))
    res(41, f"no net list on {v} while the window is open", hd is None and net(viewer).get("gate") is False, f"heading drawn {hd is not None}")
    mV = mark(sd(viewer))
    centre_mouse(viewer)
    c(viewer, f"uicursor {fmt(C)}")
    time.sleep(0.25)
    alt_click(viewer)
    own = wait_log(sd(viewer), mV, r"ping sent", 1.5)
    c(viewer, "uicursor off")
    res(41, f"{v} cannot ping while its window is open", not own, f"sent {bool(own)}")
    c(viewer, "rpanel toggle")
    closed = wait_until(lambda: not c(viewer, "rpanel").get("rwin"), 3)
    time.sleep(0.5)
    c(pinger, f"uicursor {fmt(C)}")
    time.sleep(0.3)
    alt_click(pinger)
    time.sleep(1.0)
    u = c(viewer, "uiping")
    pv = c(viewer, "uipv")
    hd = head_of(labels(viewer))
    c(pinger, "uicursor off")
    res(41, f"ping, partner cursor and net list back on {v} after closing", bool(closed) and 0 <= u.get("labelAge", -1) < 0.6 and pv.get("tagGate") is True and hd is not None,
        f"closed {bool(closed)}, ping draw {u.get('labelAge', -1):.2f} s ago, cursor {pv.get('tagGate')}, net list {hd is not None}")
    set_mode(viewer, 0)


def stage_window():
    window_dir(a, b)
    window_dir(b, a)


def model_dir(builder, viewer):
    s, t = nm(builder), nm(viewer)
    C = cam(builder)
    for obj in MODELS:
        select(builder, obj)
        bi = point(builder, C[0], C[1])
        if bi.get("obj") not in (obj, str(obj)):
            res(43, f"model {obj}: {s}'s preview on {t}", None, f"{s} could not select {obj} (buildinfo obj {bi.get('obj')})")
            leave_build_mode(builder)
            continue
        seen = wait_until(lambda: obj in c(viewer, "uipv").get("previews", []), 4)
        got = wait_until(lambda: str(obj) in c(viewer, "uipv").get("models", {}), 3)
        pv = c(viewer, "uipv")
        parts = pv.get("models", {}).get(str(obj))
        res(43, f"model {obj}: {s}'s preview has a model on {t}", bool(seen) and parts is not None and parts > 0,
            f"preview arrives {bool(seen)}, parts {parts}, modelsOff {pv.get('modelsOff')}, rma type {pv.get('rmaKnown')}")
        if got and parts is not None and parts <= 0:
            um = c(viewer, f"uimodel {obj}")
            first = (um.get("list") or [{}])[:3]
            print(f"    uimodel {obj} on {t}: prefabs {um.get('prefabs')} members {um.get('members')} withMmi {um.get('withMmi')} withRma {um.get('withRma')} egs {um.get('egs')} "
                  + " ; ".join(f"[{m.get('raw', '')} static {m.get('static', m.get('staticErr', '-'))} runtime {m.get('runtime', m.get('runtimeErr', '-'))}]" for m in first if m.get("mmi")),
                  flush=True)
            print(f"    prefab comps {um.get('prefabComps')}\n    live {um.get('live')} comps {um.get('liveComps')}", flush=True)
        leave_build_mode(builder)
        time.sleep(0.3)


def stage_model():
    model_dir(b, a)
    model_dir(a, b)


def drag(d, alt, dx=160):
    u = c(d, "uiping")
    x0, y0 = u.get("sw", 800) / 2, u.get("sh", 600) / 2
    v0 = c(d, f"vin mouse {x0:.0f} {y0:.0f}")
    time.sleep(0.15)
    if alt:
        c(d, "vin key down LeftAlt")
        time.sleep(0.12)
    c(d, "vin down 1")
    time.sleep(0.12)
    for i in range(1, 11):
        c(d, f"vin mouse {x0 + dx * i / 10:.0f} {y0:.0f}")
        time.sleep(0.05)
    time.sleep(0.3)
    c(d, "vin up 1")
    if alt:
        c(d, "vin key up LeftAlt")
    time.sleep(0.7)
    v1 = c(d, f"vin mouse {x0:.0f} {y0:.0f}")
    time.sleep(0.2)
    return math.hypot(v1["cx"] - v0["cx"], v1["cz"] - v0["cz"]), v1.get("drag", 0) - v0.get("drag", 0)


def alt_pair(d, what):
    mv0, fr0 = drag(d, False)
    mv1, fr1 = drag(d, True)
    res(46, f"Alt + right drag pans with {what} ({nm(d)})", mv0 < 1.0 and fr0 == 0 and mv1 > 3 and fr1 > 0,
        f"without Alt {mv0:.1f} m ({fr0} frames, must stay), with Alt {mv1:.1f} m ({fr1} frames)")


def stage_drag():
    for d in (a, b):
        unselect_all(d)
        tr = c(d, "find UnitTrainer 5").get("ids", "").split()
        if tr:
            c(d, f"tag {tr[0]} + Selected")
            time.sleep(0.4)
            alt_pair(d, "a selected barracks/trainer")
            unselect_all(d)
        else:
            res(46, f"Alt + right drag with a selected trainer ({nm(d)})", None, "no UnitTrainer building in this save")
        select(d, HOUSE)
        bi = c(d, "buildinfo")
        if bi.get("obj") in (HOUSE, str(HOUSE)):
            alt_pair(d, "a building selected for construction")
        else:
            res(46, f"Alt + right drag in build mode ({nm(d)})", None, f"build mode not entered (obj {bi.get('obj')})")
        leave_build_mode(d)
    # 47: paused
    c(a, "timecmd 2")
    time.sleep(1.5)
    ta0, tb0 = c(a, "sessiontime").get("t"), c(b, "sessiontime").get("t")
    time.sleep(1.5)
    ta1, tb1 = c(a, "sessiontime").get("t"), c(b, "sessiontime").get("t")
    paused = ta0 == ta1 and tb0 == tb1
    for d in (a, b):
        unselect_all(d)
        mv, fr = drag(d, False)
        res(47, f"right drag pans while paused ({nm(d)})", paused and mv > 3 and fr > 0,
            f"paused {paused} (clock A {ta0}->{ta1}, B {tb0}->{tb1}), moved {mv:.1f} m, {fr} frames")
    c(a, "timecmd 3")


def stage_rmark():
    for d in (a, b):
        if not c(d, "rpanel").get("rwin"):
            c(d, "rpanel toggle")
    if not wait_until(lambda: c(a, "rpanel").get("rwin") and c(b, "rpanel").get("rwin"), 3):
        res(48, "research windows open on both", False)
        return
    time.sleep(1.0)
    la, lb = c(a, "uiresearch list"), c(b, "uiresearch list")
    ra, rb = c(a, "research"), c(b, "research")
    done = set(str(ra.get("done", "")).split(","))
    cand = [i for i in la.get("ids", []) if str(i) not in done and str(i) != str(ra.get("cur")) and i in lb.get("ids", [])]
    if not cand:
        res(48, "a research item to mark", False, f"items A {la.get('items')} B {lb.get('items')}, cur {ra.get('cur')}")
        return
    pick = cand[0]
    mA, mB = mark("A"), mark("B")
    c(a, "vin key down LeftAlt")
    time.sleep(0.15)
    r = c(a, f"uiresearch click {pick}")
    time.sleep(0.2)
    c(a, "vin key up LeftAlt")
    la_ = wait_log("A", mA, rf"research {pick} marked \(Alt \+ click\)", 3)
    lb_ = wait_log("B", mB, rf"research marks from the partner: .*\b{pick}\b", 5)
    time.sleep(0.6)
    ua, ub = c(a, "uiresearch"), c(b, "uiresearch")
    ina = str(pick) in ua.get("marked", "").split(",")
    inb = str(pick) in ub.get("marked", "").split(",")
    res(48, "host's Alt+click marks the research for both", bool(la_) and bool(lb_) and ina and inb,
        f"item {pick} via {r.get('via', r.get('error'))}, logs A {bool(la_)} B {bool(lb_)}, marked A {ina} B {inb}")
    res(48, "blue frame shown on both", str(pick) in ua.get("visible", "").split(",") and str(pick) in ub.get("visible", "").split(","),
        f"visible A '{ua.get('visible')}' B '{ub.get('visible')}'")
    ra2, rb2 = c(a, "research"), c(b, "research")
    res(48, "the Alt+click starts no research", ra2.get("cur") == ra.get("cur") and rb2.get("cur") == rb.get("cur"),
        f"current A {ra.get('cur')} -> {ra2.get('cur')}, B {rb.get('cur')} -> {rb2.get('cur')}")
    mA = mark("A")
    c(b, "vin key down LeftAlt")
    time.sleep(0.15)
    c(b, f"uiresearch click {pick}")
    time.sleep(0.2)
    c(b, "vin key up LeftAlt")
    ok = wait_until(lambda: str(pick) not in c(a, "uiresearch").get("marked", "").split(",") and str(pick) not in c(b, "uiresearch").get("marked", "").split(","), 5)
    rb3 = c(b, "research")
    res(48, "guest's Alt+click unmarks it for both, starts nothing", bool(ok) and rb3.get("cur") == rb.get("cur"),
        f"unmarked {bool(ok)}, guest current {rb.get('cur')} -> {rb3.get('cur')}")
    for d in (a, b):
        if c(d, "rpanel").get("rwin"):
            c(d, "rpanel toggle")
    time.sleep(0.5)


def stage_notice():
    # 26: guest skip -> "Nur der Host kann überspringen" (game message in the world)
    mB = mark("B")
    c(b, "cutscene skip")
    w = wait_until(lambda: warned(b, "Nur der Host kann überspringen", 4), 3)
    lg = since("B", mB, r"guest skip blocked")
    res(26, "'Nur der Host kann überspringen' on the guest (skip in the game)", bool(w) and bool(lg) and not warned(a, "Nur der Host kann überspringen", 30),
        f"guest message {bool(w)}, log {bool(lg)}, host has none")
    cs = c(b, "cutscene")
    if cs.get("inPlay"):
        time.sleep(3.3)
        c(b, "cutscene pause")
        w = wait_until(lambda: warned(b, "Nur der Host kann pausieren", 4), 3)
        res(31, "'Nur der Host kann pausieren' on the guest in a cutscene", bool(w))
    else:
        res(31, "'Nur der Host kann pausieren / das Tempo ändern'", None, "no cutscene running in this save: not reached")
    # 28: branch panel
    time.sleep(3.3)
    r = c(b, "branchpanel show")
    if not r.get("ok"):
        res(28, "'Der Host entscheidet' (branch panel)", None, f"panel not shown on the guest: {r.get('error')}")
    else:
        time.sleep(1.0)
        mB = mark("B")
        c(b, "branchpanel left")
        w = wait_until(lambda: warned(b, "Der Host entscheidet", 4), 3)
        lg = wait_log("B", mB, r"choice: guest clicked .*blocked", 2)
        st_ = c(b, "branchpanel state")
        res(28, "'Der Host entscheidet' on the guest (branch panel click)", bool(w) and bool(lg) and not warned(a, "Der Host entscheidet", 30),
            f"guest message {bool(w)}, log {bool(lg)}, host has none, panel {str(st_)[:80]}")
        c(b, "branchpanel close")
    # 30: the host's game refuses a guest building (race: host builds on the spot first, guest's check is stale)
    time.sleep(3.3)
    C = cam(b)
    spot = None
    select(b, HOUSE)
    select(a, HOUSE)
    for gx in range(-40, 41, 8):  # 0.4.1: fui2-4 found no spot in +-20
        for gz in range(-40, 41, 8):
            x, z = C[0] + gx, C[1] + gz
            if point(b, x, z).get("allowed") == "True" and point(a, x, z).get("allowed") == "True":
                spot = (x, z)
                break
        if spot:
            break
    if not spot:
        res(30, "'Host: hier kann nicht gebaut werden'", None, "no house spot both games allow")
        leave_build_mode(a)
        leave_build_mode(b)
        return
    point(b, *spot)
    before = set(c(a, f"find BuildingBase 3000 obj {HOUSE} not CurrentBuildingForConstruction").get("ids", "").split())
    point(a, *spot)
    # 0.4.1: both click right after each other, as two players at the same moment (fui1: waiting for the host's
    # house first let the guest's own check see it, so the guest never sent its click)
    mA = mark("A")
    c(a, "cmd ConstructionBuildCommand late")
    c(b, "cmd ConstructionBuildCommand late")
    built = wait_until(lambda: new_ids(a, HOUSE, before), 4, 0.3)
    leave_build_mode(a)
    ref = wait_log("A", mA, r"guest building refused by the host's game", 5)
    if not built or not ref:
        res(30, "'Host: hier kann nicht gebaut werden'", None if not built else False,
            f"race not set up (host built {bool(built)}, host refused the guest's click {bool(ref)}; new houses {len(new_ids(a, HOUSE, before) or [])})")
        leave_build_mode(b)
        return
    w = wait_until(lambda: warned(b, "Host: hier kann nicht gebaut werden", 5), 4)
    res(30, "'Host: hier kann nicht gebaut werden' on the guest when the host refuses", bool(ref) and bool(w) and not warned(a, "Host: hier kann nicht gebaut werden", 30),
        f"host refused {bool(ref)}, guest message {bool(w)}, host has none")
    leave_build_mode(b)


def stage_win():
    # counter-run (#27): is the game's own warning line (ShowWarningMessage) visible at all, in the game and on the win screen?
    c(b, "showwarn GEGENLAUF im Spiel")
    g1 = wait_until(lambda: warned(b, "GEGENLAUF im Spiel", 4), 3)
    res(27, "counter-run: the game's warning line shows on guest B in the game", bool(g1), f"seen {bool(g1)}")
    c(a, "endmission win")
    both = wait_until(lambda: c(a, "winlose").get("open") and c(b, "winlose").get("open"), 30, 0.5)
    if not both:
        res(27, "win screen open on both", False, f"A {c(a, 'winlose').get('open')} B {c(b, 'winlose').get('open')}")
        return
    time.sleep(1.5)
    c(b, "showwarn GEGENLAUF Siegbildschirm")
    g2 = wait_until(lambda: warned(b, "GEGENLAUF Siegbildschirm", 4), 3)
    print(f"[#27 counter-run: the game's warning line on guest B's win screen] INFO seen {bool(g2)} (in the game {bool(g1)}); texts {c(b, 'uinotes').get('warnings', [])[-3:]}", flush=True)
    time.sleep(3.5)
    NOTE = "notice:Der Host entscheidet, wann es weitergeht"
    def box(d):  # the Co-op box drawn in the last repaint, and the win screen still open in the same moment
        return NOTE in c(d, "uimenu").get("buttons", "").split("|") and c(d, "winlose").get("open")
    mB = mark("B")
    c(b, "act SkipWinLose")
    w = wait_until(lambda: box(b), 3, 0.2)
    lg = wait_log("B", mB, r"guest win-screen .* waits for the host", 2)
    time.sleep(0.8)
    # throttle: a second key press right away must not bring a second box (at most one per 3 s, no stacking)
    c(b, "act SkipWinLose")
    time.sleep(0.8)
    shown = len(since("B", mB, r"guest win notice shown"))
    time.sleep(1.5)
    still = c(b, "winlose").get("open")
    host_box = NOTE in c(a, "uimenu").get("buttons", "")
    res(27, "'Der Host entscheidet, wann es weitergeht' as Co-op box over the guest's win screen (continue key)",
        bool(w) and bool(lg) and still and not host_box and shown == 1,
        f"box drawn on the open win screen {bool(w)}, log {bool(lg)}, guest still on the win screen {still}, host box {host_box}, boxes for 2 presses {shown}")
    time.sleep(1.5)
    mB = mark("B")
    c(b, "winlose skip")
    lg = wait_log("B", mB, r"guest win-screen click .* waits for the host", 3)
    w2 = wait_until(lambda: box(b), 3, 0.2)
    time.sleep(1.5)
    res(27, "guest's left click on the win screen also waits for the host, with the Co-op box", bool(lg) and bool(w2) and c(b, "winlose").get("open"), f"log {bool(lg)}, box {bool(w2)}")
    c(a, "act SkipWinLose")
    left = wait_until(lambda: not c(b, "winlose").get("open") or scene(b)[0] != "GameWorld", 30, 0.5)
    res(27, "guest leaves the win screen with the host", bool(left))


def to_menu():
    if wait_until(lambda: scene(a) == ("MainMenu", False), 10, 1):
        pass
    elif scene(a)[0] == "GameWorld":
        c(a, "tomenu")
    ok_a = wait_until(lambda: scene(a) == ("MainMenu", False), 90, 1)
    ok_b = wait_until(lambda: scene(b) == ("MainMenu", False), 40, 1)
    if not ok_b and scene(b)[0] == "GameWorld":
        c(b, "tomenu")
        ok_b = wait_until(lambda: scene(b) == ("MainMenu", False), 60, 1)
    return ok_a, ok_b


def stage_menu():
    for d in (a, b):
        call(d, "vin off")
    ok_a, ok_b = to_menu()
    if not (ok_a and ok_b):
        res(19, "both copies in the main menu", False, f"A {scene(a)} B {scene(b)}")
        return
    time.sleep(3)
    for d in (a, b):
        host = d is a
        m = c(d, "uimenu")
        drawn = m.get("drawn", "").split("|")
        label = m.get("label", "")
        tx = texts(d)
        verok = bool(re.search(r"\d+\.\d+\.\d+", label)) and (not EXPECT_VER or label.startswith(EXPECT_VER))
        res(23, f"version line 'Co-op <Plugin.Label>' under the panel ({nm(d)})", ("version:" + label) in drawn and ("Co-op " + label) in tx and verok,
            f"label '{label}'" + (f", want {EXPECT_VER}" if EXPECT_VER else ""))
        res(19, f"CO-OP-SEITE button drawn ({nm(d)})", "CO-OP-SEITE" in drawn and "CO-OP" not in drawn, f"role {m.get('role')}")
        line = "Freund verbunden. Starte oder lade ein Spiel." if host else "Verbunden. Warte auf das Spiel des Hosts ..."
        res(20 if host else 21, f"panel line '{line}' ({nm(d)})", line in tx, f"connected {m.get('connected')}")
        # page
        mm = mark(sd(d))
        c(d, "coopui press CO-OP-SEITE")
        pg = wait_until(lambda: c(d, "uimenu").get("page"), 3)
        res(19, f"CO-OP-SEITE opens the co-op page ({nm(d)})", bool(pg) and bool(since(sd(d), mm, r"co-op page opened")))
        time.sleep(0.8)
        tx = texts(d)
        btn = c(d, "uimenu").get("drawn", "").split("|")
        res(22, f"name line 'Dein Name' <name> '(dein Steam-Name)' ({nm(d)})", "Dein Name" in tx and "(dein Steam-Name)" in tx and ME[sd(d)] in tx,
            f"name matches {ME[sd(d)] in tx}")
        res(23, f"version line on the page ({nm(d)})", ("Co-op " + label) in tx)
        need = ["Spiel hosten", "Beitreten"]
        if host:
            need += ["Freund verbunden.", "Danach startest oder lädst du ganz normal ein Spiel. Dein Freund kommt automatisch mit."]
            miss = [x for x in need if x not in tx]
            # as in 0.3.10 (CoopMenu "if (!conn)"): the Steam invite list is only drawn while no friend is connected
            if "Freund einladen (Steam):" in tx:
                miss.append("invite list must be hidden while the friend is connected")
            code = any(t.startswith("Dein Code: ") and len(t) > 12 for t in tx)
            res(20, "host section: 'Freund verbunden.', next steps, 'Dein Code:', no invite list while connected, WEITER ZUM SPIEL", not miss and code
                and all(x in btn for x in ("WEITER ZUM SPIEL", "CODE KOPIEREN", "ZURÜCK")) and "SPIEL HOSTEN" not in btn,
                f"missing {miss}, code line {code}, buttons ok {all(x in btn for x in ('WEITER ZUM SPIEL', 'CODE KOPIEREN', 'ZURÜCK'))}")
            res(21, "join section on the host: 'Du bist Host. Dein Freund tritt dir bei.'", "Du bist Host. Dein Freund tritt dir bei." in tx
                and "VERBINDEN" not in btn)
        else:
            need += ["Du trittst gerade einem Spiel bei.", "Verbunden. Warte auf das Spiel des Hosts ..."]
            miss = [x for x in need if x not in tx]
            res(21, "guest page: 'Du trittst gerade einem Spiel bei.', 'Verbunden. Warte auf das Spiel des Hosts ...'", not miss
                and "SPIEL HOSTEN" not in btn and "VERBINDEN" not in btn, f"missing {miss}")
        mm = mark(sd(d))
        c(d, "coopui press ZURÜCK")
        cl = wait_until(lambda: not c(d, "uimenu").get("page"), 3)
        res(19, f"ZURÜCK closes the page ({nm(d)})", bool(cl) and bool(since(sd(d), mm, r'test press "ZURÜCK"')))
        if host:
            c(d, "coopui press CO-OP-SEITE")
            wait_until(lambda: c(d, "uimenu").get("page"), 3)
            time.sleep(0.4)
            c(d, "coopui press WEITER ZUM SPIEL")
            cl = wait_until(lambda: not c(d, "uimenu").get("page"), 3)
            res(20, "WEITER ZUM SPIEL closes the page (host)", bool(cl))
    res(19, "Esc closes the co-op page", None, "human-only: Esc is read from the IMGUI event (CoopMenu.DrawPage), not reachable by the bot (see proposed diff)")
    res(25, "'Zum Beitreten bitte ins Hauptmenü gehen.'", None, "human-only: needs a Steam join request while in a game")
    # 26 in the menu: the overlay box (the game's message does not exist there)
    mB = mark("B")
    c(b, "cutscene skip")
    nb = wait_until(lambda: c(b, "uinotes").get("menuNotice") == "Nur der Host kann überspringen", 3)
    tx = texts(b)
    na = c(a, "uinotes").get("menuNotice")
    res(26, "framed box 'Co-op' / 'Nur der Host kann überspringen' on the guest in the main menu", bool(nb) and "Nur der Host kann überspringen" in tx
        and "Co-op" in tx and na == "" and bool(since("B", mB, r"notice via overlay \(menu\)")), f"guest box {bool(nb)}, drawn {'Nur der Host kann überspringen' in tx}, host box '{na}'")
    # 29: campaign map on the guest
    r = c(b, "campmap open 0")
    if not wait_until(lambda: c(b, "campmap state").get("open"), 4):
        res(29, "'Koop: Der Host wählt und startet die Mission.'", None, f"campaign map did not open on the guest ({r.get('error', r.get('open'))})")
        return
    time.sleep(1.0)
    lst = c(b, "campaign").get("list", "").split("~")
    mid = next((e.split()[0] for e in lst if e and "ONLYCUTSCENE" not in e and e.split()[0].lstrip("-").isdigit()), None)
    if mid is None:
        res(29, "'Koop: Der Host wählt und startet die Mission.'", None, "no playable mission id in the campaign list")
        return
    mB = mark("B")
    c(b, f"mapstart {mid} 0")
    w = wait_until(lambda: mapmsg(b, "Der Host wählt und startet die Mission.", 5), 3)
    lg = wait_log("B", mB, r"campflow: guest (custom )?mission start blocked", 2)
    time.sleep(3)
    sb = scene(b)
    res(29, "'Koop: Der Host wählt und startet die Mission.' on the guest's map, no start", bool(w) and bool(lg) and sb == ("MainMenu", False)
        and not mapmsg(a, "Der Host wählt und startet die Mission.", 60), f"map message {bool(w)}, log {bool(lg)}, guest scene {sb}")


# ---------------------------------------------------------------- main

a, b, joined = start(SAVE)
res(0, "join", joined)
if not joined:
    print(f"==== 0 pass / 1 fail")
    sys.exit(1)
try:
    for d in (a, b):
        n = c(d, "uinet")
        ME[sd(d)] = n.get("me", "")
        c(d, "vin on")
        r = c(d, "uirec on")
        res(0, f"label recorder on {nm(d)}", r.get("ok"), r.get("error", ""))
        r = c(d, "uicursor off")
        res(0, f"test cursor on {nm(d)}", r.get("ok"), r.get("error", ""))
        u = c(d, "uiping")
        print(f"  {nm(d)}: screen {u.get('sw')}x{u.get('sh')}, camera centre {u.get('cam')}, role {n.get('role')}, name set {bool(ME[sd(d)])}", flush=True)
    print(f"stages {STAGES}" + (f", version {EXPECT_VER}" if EXPECT_VER else ""), flush=True)
    for s in STAGES:
        t0 = time.time()
        print(f"---- stage {s}", flush=True)
        fn = globals().get("stage_" + s)
        if fn is None:
            res(0, f"stage {s}", False, "unknown stage")
            continue
        try:
            fn()
        except Dead:
            raise
        except Exception as ex:  # a bot error ends only this stage
            res(0, f"stage {s} ran", False, f"bot error {type(ex).__name__}: {safe(ex)}")
        finally:
            for d in (a, b):  # inputs back to neutral after every stage
                call(d, "vin key up LeftAlt")
                call(d, "vin up 0")
                call(d, "vin up 1")
                call(d, "uicursor off")
                call(d, "uinet delay 0")
        print(f"---- stage {s} took {time.time() - t0:.0f} s", flush=True)
    errs = [e for e in since("A", 0, r"ERROR|Exception") + since("B", 0, r"ERROR|Exception")]
    res(0, "no mod errors in the logs", not errs, f"{len(errs)} {[safe(e)[:120] for e in errs[:3]]}")
except Dead as ex:
    res(0, "copies alive", False, safe(ex))
finally:
    for d in (a, b):
        for cmd in ("feature ping on", "uinet delay 0", "uicursor off", "uirec off", "vin off", "timecmd 3"):
            call(d, cmd)
npass = sum(1 for r in results if r[2] is True)
nfail = sum(1 for r in results if r[2] is False)
print(f"==== {npass} pass / {nfail} fail")
sys.exit(0 if nfail == 0 else 1)
