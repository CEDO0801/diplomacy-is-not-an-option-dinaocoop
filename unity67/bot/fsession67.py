"""0.4.1 session rows in a running game (host A + guest B over TCP), group SESSION/CAMPAIGN.
Run: run-fpair.ps1 -Bot fsession67.py -Save "<save>" -BotArg "<stages>"   stages (comma list, default all):
  ver    #8   version refusal: the connected guest sends a join request with another mod version (sessjoinv); the host
              refuses with the version text, the guest's co-op status shows it; the normal join had no refusal.
  guard  #108 a thrown test error in a guarded path (Guard.Report) and in a driver handler: logged, the game runs on.
  stall  #109 the main thread blocked 4.5 s inside the TestApi driver handler: watchdog line names it, FrameWatch shows it.
  traffic #18 Traffic.cs numbers (coopui traffic) against the transport's byte counter over the same 30 s, and the limit.
  drop   #7   the guest's TCP link is closed (sessdrop): the guest reconnects by itself, sends ready, the host streams again.
  save   #9   the guest saves (the save panel's handler): the save goes to the host, the guest writes nothing locally.
  load   #6   the host loads that save: the guest is told (hostloading) and follows into the new world.
  leave  #5   the guest quits to its menu (QuitToMenu): host notes it; the host loads the start save, the guest follows.
Test copies only (probe ports 47811/47812). No Steam, no clipboard."""
import re
import sys
import time

from fsesslib67 import Mark, both_in_game, call, clock, dead, finish, lines, res, save_names, ss, st, until
from pair67 import start

SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"
ARG = sys.argv[2] if len(sys.argv) > 2 else "all"
ALL = ["ver", "guard", "stall", "traffic", "drop", "save", "load", "leave"]
STAGES = ALL if ARG in ("all", "x", "") else [s for s in ARG.split(",") if s in ALL]
TEST_SAVE = "sesstest" + time.strftime("%H%M%S")  # unique per run: RemoveGame does not clear the list at once (#9)

a, b, joined = start(SAVE)
res("0", "guest joined the host's game", joined, f"host {st(a)} guest {st(b)}")
if not joined:
    dead(("A", a), ("B", b))
    finish()
for d in (a, b):
    call(d, "log fsession67 stages " + ",".join(STAGES))
print("A sessstate:", ss(a))
print("B sessstate:", ss(b))
VER = ss(a).get("version", "?")


def runs(d, secs=3.0):
    c0 = clock(d)
    time.sleep(secs)
    return clock(d) - c0 > 0.3


def census_n(d):
    # census has no "n" field: count the moving entries of its list ("cat obj x z mover idx hp;")
    lst = call(d, "census").get("list") or ""
    return sum(1 for x in lst.split(";") if len(x.split()) >= 5 and x.split()[4] == "1")


def near(x, y, tol=0.05, slack=3):
    return abs(x - y) <= max(slack, tol * max(x, y))


# ---------------------------------------------------------------- #8 version refusal
if "ver" in STAGES:
    m0 = Mark()
    early = [ln for ln in lines("A") if "join refused" in ln]
    res("8", "normal join (same version): no refusal", not early and bool([ln for ln in lines("A") if "join: sent save" in ln]),
        f"refusals {len(early)}")
    r = call(b, "sessjoinv 0.0.0-test")
    print("B sessjoinv:", r)
    ah = m0.wait("A", r"join refused: guest mod version 0\.0\.0-test, mine " + re.escape(VER), 15)
    bh = m0.wait("B", r"host refused: Der Host hat Co-op-Mod", 15)
    want = f"Der Host hat Co-op-Mod {VER}, du 0.0.0-test. Bitte gleiche Version installieren."
    stat = ss(b).get("status", "")
    res("8", "host refuses the other version", bool(ah), (ah or ["no 'join refused' line"])[-1][-140:])
    res("8", "guest gets the refusal text", stat == want and bool(bh), f"status '{stat}'")
    res("8", "refusal does not end the running session", ss(b).get("connected") is True and ss(a).get("connected") is True and runs(a),
        f"A {st(a)} B {st(b)}")

# ---------------------------------------------------------------- #108 guard
if "guard" in STAGES:
    m0 = Mark()
    r = call(a, "sessguard 5")
    lg = m0.wait("A", r"ERROR in TestApiSession\.guard \(caught, game continues\)", 10)
    time.sleep(2)
    lg = m0.since("A", r"ERROR in TestApiSession\.guard \(caught, game continues\)")
    fu = m0.since("A", r"ERROR in TestApiSession\.guard: further InvalidOperationException not logged")
    res("108", "guarded error logged 3x then capped", len(lg) == 3 and len(fu) == 1, f"thrown {r.get('thrown')}, logged {len(lg)}, capped {len(fu)}")
    res("108", "game runs on after the guarded errors", runs(a) and runs(b) and not dead(("A", a), ("B", b)))
    m1 = Mark()
    r = call(a, "sessguard 3 driver")
    time.sleep(4)
    dl = m1.since("A", r"driver SimLast/TestApiSession\.throw: .*sessguard driver test throw", "out")
    s = ss(a)
    res("108", "driver handler error logged (LogOutput), all 3 thrown", len(dl) == 3 and s.get("guardThrown", 0) >= 3 and s.get("guardArmed") == 0,
        f"lines {len(dl)}, thrown {s.get('guardThrown')}, armed {s.get('guardArmed')}")
    res("108", "game runs on after the driver errors", runs(a) and runs(b) and ss(b).get("connected") is True)

# ---------------------------------------------------------------- #109 watchdog / FrameWatch
if "stall" in STAGES:
    m0 = Mark()
    time.sleep(15)
    quiet = m0.since("A", r"main thread stuck", "dog")
    res("109", "no watchdog line in normal play (15 s)", not quiet, "; ".join(quiet)[:200])
    on = [ln for ln in lines("A", "dog") if "watchdog on" in ln]
    res("109", "watchdog started", bool(on))
    conn0 = ss(b).get("connection")
    m1 = Mark()
    r = call(a, "sessstall 4500")
    print("A sessstall:", r)
    stuck = m1.wait("A", r"main thread stuck [3-9][.,]\d s .*driver handler 'TestApi'", 10, "dog")
    back = m1.wait("A", r"main thread resumed after [4-9][.,]\d s", 10, "dog")
    res("109", "watchdog names the stuck handler", bool(stuck), (stuck or ["none"])[-1][-160:])
    res("109", "watchdog sees the main thread resume", bool(back), (back or ["none"])[-1][-80:])
    fw = m1.wait("A", r"frames: \d+, average [\d.,]+ ms, longest (\d+) ms", 45)
    longest = max((int(re.search(r"longest (\d+) ms", x).group(1)) for x in fw), default=0)
    res("109", "FrameWatch reports the long frame", longest >= 4000, f"longest {longest} ms" + (f" | {fw[-1][-140:]}" if fw else " (no frames line in 45 s)"))
    c1 = ss(b).get("connection")
    res("109", "session survives the 4.5 s stall", ss(b).get("connected") is True and runs(a) and runs(b),
        f"guest connection {conn0} -> {c1}")

# ---------------------------------------------------------------- #18 traffic
if "traffic" in STAGES:
    call(a, "coopui traffic reset")
    s0, t0 = ss(a), time.time()
    m0 = Mark()
    time.sleep(30)
    rep = call(a, "coopui traffic").get("result", "")
    s1, t1 = ss(a), time.time()
    m = re.search(r"secs=([\d.,]+) total=([\d.,]+)KB/s", rep)
    total = float(m.group(2).replace(",", ".")) if m else -1
    sent = (s1.get("sent", 0) - s0.get("sent", 0)) / 1024 / max(1, t1 - t0)
    rate = s1.get("rateKB", 0)
    print("A traffic:", rep[:400])
    res("18", "traffic report has numbers", total > 0 and "unit parts" in rep, rep[:120])
    res("18", "traffic total matches the transport bytes (0.7x..1.3x; payload vs frames)", total > 0 and sent > 0 and 0.7 <= total / sent <= 1.3,
        f"report {total:.1f} KB/s, transport {sent:.1f} KB/s")
    res("18", "traffic below the rate limit", 0 < total < rate, f"{total:.1f} KB/s < {rate} KB/s")
    ln = m0.wait("A", r"traffic secs=", 20)
    up = m0.since("A", r"rtt [\d]+ ms .*up ([\d.,]+) down")
    res("18", "host log has traffic and rtt lines", bool(ln) and bool(up), ((ln or ["no traffic line"])[-1])[-120:])

# ---------------------------------------------------------------- #7 reconnect
if "drop" in STAGES:
    for rnd in (1, 2):
        c0 = ss(b).get("connection", -1)
        m0 = Mark()
        r = call(b, "sessdrop")
        print(f"B sessdrop {rnd}:", r)
        if not r.get("ok"):
            res("7", f"drop {rnd}: link closed", False, str(r))
            break
        lost = m0.wait("B", r"lost host connection|receive stopped", 15)
        back = m0.wait("B", r"connected to host", 30)
        ready = m0.wait("B", r"sent ready on connection", 40)
        hd = m0.wait("A", r"guest disconnected", 15)
        hc = m0.wait("A", r"guest connected", 30)
        gr = until(lambda: ss(a).get("guestReady") is True, 40, 2)
        c1 = ss(b).get("connection", -1)
        res("7", f"drop {rnd}: guest notices the loss", bool(lost), (lost or ["none"])[-1][-80:])
        res("7", f"drop {rnd}: guest reconnects (connection {c0} -> {c1})", bool(back) and c1 > c0 and ss(b).get("connected") is True)
        res("7", f"drop {rnd}: host sees disconnect and connect", bool(hd) and bool(hc))
        res("7", f"drop {rnd}: guest ready again, host streams", bool(ready) and bool(gr))
        time.sleep(15)
        na, nb = census_n(a), census_n(b)
        res("7", f"drop {rnd}: same unit count after the reconnect", na > 0 and near(na, nb), f"host {na} guest {nb}")
        res("7", f"drop {rnd}: both clocks run", runs(a) and runs(b))
        if dead(("A", a), ("B", b)):
            finish()

# ---------------------------------------------------------------- #9 guest save
if "save" in STAGES:
    for d in (a, b):
        if TEST_SAVE in save_names(d):
            call(d, f"sessdelsave {TEST_SAVE}")
    # 0.4.1 fsess4: in 6.7 the removal shows in the save list only a few seconds later
    until(lambda: TEST_SAVE not in save_names(a) and TEST_SAVE not in save_names(b), 20, 1)
    pre = (TEST_SAVE in save_names(a), TEST_SAVE in save_names(b))
    m0 = Mark()
    r = call(b, f"sesssave {TEST_SAVE}")
    print("B sesssave:", r)
    gl = m0.wait("B", rf"save '{TEST_SAVE}' sent to the host \(the guest does not save locally\)", 20)
    hl = m0.wait("A", rf"saving '{TEST_SAVE}' for the guest", 30)
    on_a = until(lambda: TEST_SAVE in save_names(a), 40, 2)
    time.sleep(3)
    on_b = TEST_SAVE in save_names(b)
    res("9", "no test save before", pre == (False, False), f"{pre}")
    res("9", "guest save goes to the host (log both sides)", bool(gl) and bool(hl))
    res("9", "host has the save file", bool(on_a))
    res("9", "guest wrote no local save", on_b is False)
    res("9", "game runs on after the save", runs(a) and runs(b))

# ---------------------------------------------------------------- #6 host loads another save
if "load" in STAGES:
    target = TEST_SAVE if TEST_SAVE in save_names(a) else SAVE
    m0 = Mark()
    print(f"A load {target}:", call(a, f"load {target}"))
    hl = m0.wait("A", r"host loads another save: guest told", 60)
    gl = m0.wait("B", r"host is loading another save", 60)
    # the host waits on its own loading screen ("press a key") until the bot presses continue: both_in_game first
    ok = both_in_game(a, b, 300)
    # 0.4.1 fsess4: the guest is still in its old world while the host loads: wait for its join, then both in game again
    gj = m0.wait("B", r"join: loading the host's save", 90)
    gd = m0.wait("B", r"join: loaded, continuing", 90)
    ok = both_in_game(a, b, 300) and ok
    res("6", "host tells the guest (hostloading)", bool(hl) and bool(gl))
    res("6", "guest loads the host's new save", bool(gj) and bool(gd), (gj or ["no join line"])[-1][-100:])
    res("6", "both in the new world", ok, f"A {st(a)} B {st(b)}")
    time.sleep(10)
    na, nb = census_n(a), census_n(b)
    res("6", "same unit count in the new world", na > 0 and near(na, nb), f"host {na} guest {nb}")
    if dead(("A", a), ("B", b)):
        finish()

# ---------------------------------------------------------------- #5 guest leaves, follows the host's next game
if "leave" in STAGES:
    m0 = Mark()
    print("B tomenu:", call(b, "tomenu"))
    gl = m0.wait("B", r"guest leaves its game: nothing is written into it any more", 60)
    hl = m0.wait("A", r"the guest left its game", 30)
    inmenu = until(lambda: st(b).get("scene") == "MainMenu" and not st(b).get("loading"), 120, 2)
    res("5", "guest leaves (log both sides)", bool(gl) and bool(hl))
    res("5", "guest in its menu, host plays on", bool(inmenu) and ss(a).get("guestLeft") is True and runs(a), f"A {st(a)} B {st(b)}")
    time.sleep(10)
    res("5", "guest stays in its menu while the host plays", st(b).get("scene") == "MainMenu", f"B {st(b)}")
    m1 = Mark()
    print(f"A load {SAVE}:", call(a, f"load {SAVE}"))
    hw = m1.wait("A", r"host loads a game: the guest waits in its menu and gets it", 60)
    # 0.4.1 fsess4: the host sends its save after its loading screen; both_in_game presses continue there
    ok = both_in_game(a, b, 300)
    gj = m1.wait("B", r"join: loading the host's save", 120)
    ok = both_in_game(a, b, 300) and ok
    res("5", "host load brings the waiting guest", bool(hw) and bool(gj))
    res("5", "both in the host's next game", ok and ss(a).get("guestLeft") is False, f"A {st(a)} B {st(b)}")

# ---------------------------------------------------------------- cleanup
for d in (a, b):
    if not call(d, "ping").get("dead") and TEST_SAVE in save_names(d):
        print("cleanup:", call(d, f"sessdelsave {TEST_SAVE}"))
dead(("A", a), ("B", b))
finish()
