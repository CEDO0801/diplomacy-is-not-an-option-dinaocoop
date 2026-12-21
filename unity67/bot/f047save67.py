"""0.4.7 (save worker): the guest gets its own copy of every save the host's game writes (SaveCopy.cs, feature
"savecopy"). Local TCP, pair 1 or pair 2 (DINAO_PAIR=2: C-rel host, D-rel guest; named A and B here).
Usage: f047save67.py <save> [stages]     default save "City of Joy, mission start"
stages (comma list, default "copy,bad,mut,rehost"):
  copy    host saves -> the guest has "Co-op <host> <date>" in its save list, byte-identical to the host's two files,
          notice on screen; a second save, a save the guest asks for and a quicksave update that copy; an autosave goes
          to "... Auto" and leaves the manual copy alone; after "scopy forget" (= game restarted) and with foreign files
          on the names, the copy takes a new name and replaces nothing.
  bad     the host sends a wrong checksum (test fault): the guest refuses, writes nothing, leaves no temp file.
  mut     mutation: savecopy off on the host, then on the guest -> no copy (red as expected); on again -> copy.
  rehost  same processes: both leave, the former guest loads its copy from the main menu like the load panel, hosts
          (test TCP), the former host joins it -> both in the game, clocks run; a save there gives the new guest a copy.
  fresh   run started with -RoleB off, after a run with "rehost": two freshly started games; the former guest loads the
          copy it got in the earlier run, hosts, the other side joins. (-Save is not used.)
Test copies only; saves go to each test copy's own LocalLow folder."""
import json
import os
import re
import sys
import time

import loadlock
from drv import wait_port
from fsesslib67 import Mark, call, clock, finish, ingame, lines, menus, res, save_names, st, until

SAVE = sys.argv[1] if len(sys.argv) > 1 and sys.argv[1] else "City of Joy, mission start"
STAGES = [s for s in (sys.argv[2] if len(sys.argv) > 2 and sys.argv[2] not in ("", "x", "all") else "copy,bad,mut,rehost").split(",") if s]
PA, PB = (47813, 47814) if os.environ.get("DINAO_PAIR") == "2" else (47811, 47812)
PORT = 47910 if os.environ.get("DINAO_PAIR") == "2" else 47900   # the pair's co-op port (run-fpair-rel.ps1)
KEEP = "D:/coop-test/scratch-047save/lastcopy.json"
NAME_RE = r"^Co-op .+ \d{4}-\d\d-\d\d \d\d-\d\d( \(\d+\))?$"
TOGGLED = []
a = b = None


class Dead(Exception):
    pass


def c(d, cmd):
    r = call(d, cmd)
    if r.get("dead"):
        raise Dead(f"{'A' if d is a else 'B'} not answering on '{cmd}': {r.get('error')}")
    return r


def feature(d, name, on):
    r = c(d, f"feature {name} {'on' if on else 'off'}")
    key = (d is a, name)
    if not on and key not in TOGGLED:
        TOGGLED.append(key)
    if on and key in TOGGLED:
        TOGGLED.remove(key)
    return r


def sc(d):
    return c(d, "scopy state")


def fi(d, name):
    return c(d, f"scopy file {name}")


def same(x, y):
    return bool(x.get("exists") and y.get("exists") and x.get("sha") and x.get("sha") == y.get("sha")
                and x.get("datSha") and x.get("datSha") == y.get("datSha"))


def brief(f):
    return f"{f.get('name')}: {f.get('size')} B {str(f.get('sha'))[:10]} / dat {f.get('datSize')} B {str(f.get('datSha'))[:10]}"


def host_wrote(host, name, before, secs=40):
    """The host's game wrote <name> anew and its save is over."""
    def done():
        e = c(host, f"rsave exists {name}")
        return e if e.get("exists") and e.get("mtime") != before.get("mtime") and not c(host, "rsave state").get("started") else None
    return until(done, secs, 0.5)


def save_and_wait(host, guest, cmd_on, cmd, name, wait=40):
    """<cmd> on <cmd_on> makes the host's game save <name>. Returns (host file written, copy arrived, seconds, guest state)."""
    g0 = sc(guest)
    before = c(host, f"rsave exists {name}")
    t0 = time.time()
    r = c(cmd_on, cmd)
    wrote = host_wrote(host, name, before)
    t1 = time.time()
    got = until(lambda: sc(guest).get("done", 0) > g0.get("done", 0), wait, 0.4) if wrote else None
    g1 = sc(guest)
    print(f"    {cmd}: {r.get('how') or r.get('name') or r} host file {bool(wrote)} after {t1 - t0:.1f} s, copy {bool(got)} after {time.time() - t1:.1f} s more; "
          f"guest done {g0.get('done')}->{g1.get('done')} refused {g1.get('refused')} dropped {g1.get('dropped')} last '{g1.get('lastFile')}'", flush=True)
    return bool(wrote), bool(got), time.time() - t1, g1


def start(save):
    """pair67.start for either pair: host A loads <save>, guest B joins through the mod's save transfer."""
    t0 = time.time()
    x = wait_port(PA, 300)
    y = wait_port(PB, 300)
    print(f"drivers up after {time.time() - t0:.0f} s  A {st(x)}  B {st(y)}", flush=True)
    until(lambda: call(x, "saves").get("ok"), 180, 2)
    call(x, f"log f047save load {save}")
    print("A load:", call(x, f"load {save}"), flush=True)
    end = time.time() + 240
    ok = False
    while time.time() < end:
        r = call(x, "continue")
        sa = st(x)
        if r.get("ok") or (r.get("error") == "no loading screen" and sa.get("scene") == "GameWorld" and not sa.get("loading") and sa.get("coopWorld")):
            ok = True
            break
        time.sleep(2)
    if not ok:
        print("A NO CONTINUE:", st(x), flush=True)
        return x, y, False
    time.sleep(2)
    if call(x, "mpanel").get("flag"):
        print("A mission briefing open, closing it like OK:", call(x, "mpanel toggle").get("ok"), flush=True)
    t1 = time.time()
    last = None
    while time.time() < t1 + 300:
        sb = st(y)
        if sb != last:
            print(f"  B t+{time.time() - t1:4.0f}s {sb}", flush=True)
            last = sb
        if sb.get("dead"):
            return x, y, False
        if sb.get("scene") == "GameWorld" and not sb.get("loading") and (sb.get("timeScale") or 0) > 0:
            print(f"guest joined after {time.time() - t1:.0f} s", flush=True)
            return x, y, True
        if sb.get("loading"):
            call(y, "continue")
        time.sleep(3)
    return x, y, False


# ---------------------------------------------------------------- stages

def stage_copy():
    m = Mark()
    s0 = sc(b)
    print("  guest before:", {k: s0.get(k) for k in ("role", "on", "done", "refused", "dir", "gameDir", "copies", "temps")}, flush=True)
    print("  host before:", {k: sc(a).get(k) for k in ("role", "on", "connected", "guestReady", "guestLeft", "hostSaves", "hostSent", "dir")}, flush=True)
    res(1, "setup: feature on, guest in the game, mod folder = the game's save folder",
        s0.get("on") is True and s0.get("role") == "Guest" and os.path.normpath(s0.get("dir") or "x") == os.path.normpath((s0.get("gameDir") or "y").rstrip("/")),
        f"dir {s0.get('dir')} gameDir {s0.get('gameDir')}")
    known = set(s0.get("copies") or [])

    # 1 host saves like the save panel
    wrote, got, secs, g = save_and_wait(a, b, a, "rsave menu sc_h1", "sc_h1")
    n1 = g.get("lastFile") or ""
    note = g.get("notice") or ""
    seen = until(lambda: (call(b, "sessnotice " + note).get("hits") or 0) > 0, 4, 0.2) if note else None
    res(1, "host saves -> the guest wrote a copy", wrote and got, f"'{n1}' {secs:.1f} s after the host's file; host log {m.since('A', r'save copy: .sc_h1. sent')[-1:]}")
    if not got:
        return
    res(1, "copy name 'Co-op <host> yyyy-MM-dd HH-mm', a new file", bool(re.match(NAME_RE, n1)) and n1 not in known, n1)
    fa, fb = fi(a, "sc_h1"), fi(b, n1)
    res(1, "copy = the host's two files, byte for byte (SHA-256)", same(fa, fb), f"host {brief(fa)} | guest {brief(fb)}")
    res(1, "the game's save list on the guest shows the copy (header readable)", fb.get("listed") is True and fb.get("header") is True,
        f"listed {fb.get('listed')} header {fb.get('header')} panel {fb.get('panel')} cfg {fb.get('cfg')} newest '{fb.get('newest')}' of {fb.get('listCount')} {fb.get('listErr') or ''}")
    res(1, "notice 'Spielstand kopiert: <name>' / 'Save copied: <name>' on the guest's screen",
        note in ("Spielstand kopiert: " + n1, "Save copied: " + n1) and bool(seen), f"text '{note}' on screen {bool(seen)} log {m.since('B', r'notice')[-1:]}")
    res(1, "no temp file left", not g.get("temps"), str(g.get("temps")))
    ncopies = len(g.get("copies") or [])

    # 2 a second host save updates the same copy
    wrote, got, secs, g = save_and_wait(a, b, a, "rsave menu sc_h2", "sc_h2")
    fa2, fb2 = fi(a, "sc_h2"), fi(b, n1)
    res(1, "second host save: same copy updated, no new file", got and g.get("lastFile") == n1 and len(g.get("copies") or []) == ncopies and same(fa2, fb2),
        f"last '{g.get('lastFile')}' files {len(g.get('copies') or [])} (before {ncopies}) host {brief(fa2)} | guest {brief(fb2)}")
    res(1, "INFO the two host saves differ (so 'updated' is visible in the checksum)", None, f"{fa.get('sha') != fa2.get('sha')}")

    # 3 the guest saves (its game sends the name to the host, the host's game saves)
    mg = Mark()
    wrote, got, secs, g = save_and_wait(a, b, b, "rsave menu sc_g1", "sc_g1")
    fa3, fb3 = fi(a, "sc_g1"), fi(b, n1)
    own = fi(b, "sc_g1")
    res(1, "guest saves: the host's game saves, the guest's copy is that save", wrote and got and g.get("lastFile") == n1 and same(fa3, fb3)
        and bool(mg.since("A", r"saving 'sc_g1' for the guest")), f"host {brief(fa3)} | guest {brief(fb3)} | host log {mg.since('A', r'for the guest')[-1:]}")
    res(1, "INFO the guest's game wrote no 'sc_g1' of its own", None, f"exists {own.get('exists')} dat {own.get('dat')}")

    # 4 quicksave
    wrote, got, secs, g = save_and_wait(a, b, a, "rsave quick", "QuickSave")
    fa4, fb4 = fi(a, "QuickSave"), fi(b, n1)
    res(1, "host quicksave: same copy updated", wrote and got and g.get("lastFile") == n1 and same(fa4, fb4), f"host {brief(fa4)} | guest {brief(fb4)}")

    # 5 autosave: its own name, the manual copy stays
    wrote, got, secs, g = save_and_wait(a, b, a, "scopy autosave AutoSave_1", "AutoSave_1")
    nauto = g.get("lastFile") or ""
    fa5, fb5, keep = fi(a, "AutoSave_1"), fi(b, nauto), fi(b, n1)
    res(1, "host autosave: copy '<name> Auto', the manual copy untouched", wrote and got and nauto.endswith(" Auto") and nauto != n1 and same(fa5, fb5)
        and keep.get("sha") == fb4.get("sha"), f"auto '{nauto}' host {brief(fa5)} | guest {brief(fb5)} | manual {brief(keep)}")
    note_auto = g.get("notice") or ""
    wrote, got, secs, g = save_and_wait(a, b, a, "rsave menu sc_h3", "sc_h3")
    note_manual = g.get("notice") or ""
    wrote2, got2, secs, g = save_and_wait(a, b, a, "scopy autosave AutoSave_1", "AutoSave_1")
    res(1, "autosave notice only once per host world (manual saves always tell)",
        nauto in note_auto and note_manual.endswith(n1) and got and got2 and g.get("notice") == note_manual and g.get("lastFile") == nauto,
        f"auto 1 '{note_auto}' | manual '{note_manual}' | after auto 2 '{g.get('notice')}' last '{g.get('lastFile')}'")

    # 6 never replace a file this run did not write: after "forget" (as after a restart) and with foreign files on the names
    before = fi(b, n1)
    prefix = n1[:-16] if re.search(r"\d{4}-\d\d-\d\d \d\d-\d\d$", n1) else None
    planted = []
    forgot = c(b, "scopy forget")
    if prefix:
        now = time.mktime(time.strptime(sc(b).get("now"), "%Y-%m-%d %H-%M-%S"))
        for k in range(3):
            nm = prefix + time.strftime("%Y-%m-%d %H-%M", time.localtime(now + 60 * k))
            r = c(b, f"scopy plant {nm}")
            if r.get("ok"):
                planted.append(nm)
    try:
        wrote, got, secs, g = save_and_wait(a, b, a, "rsave menu sc_h4", "sc_h4")
        n2 = g.get("lastFile") or ""
        fa6, fb6, after = fi(a, "sc_h4"), fi(b, n2), fi(b, n1)
        taken = set(planted) | {n1}
        res(1, "after a restart / on a foreign file: new name '... (2)', nothing replaced",
            got and n2.endswith(" (2)") and n2[:-4] in taken and same(fa6, fb6) and after.get("sha") == before.get("sha") and fa6.get("sha") != before.get("sha"),
            f"forgot {forgot.get('forgot')} planted {planted} new '{n2}' = host {same(fa6, fb6)}; old copy unchanged {after.get('sha') == before.get('sha')}")
    finally:
        gone = [c(b, f"scopy unplant {nm}").get("removed") for nm in planted]
    res(1, "the foreign files are untouched (still the planted content)", bool(planted) and all(gone), f"{len(planted)} planted, removed as planted {gone}")
    hs = sc(a)
    res(1, "INFO host counters", None, str({k: hs.get(k) for k in ("hostSaves", "hostSent", "hostSkipped", "hostDropped", "hostFailed")}))


def stage_bad():
    g0 = sc(b)
    last = g0.get("lastFile") or ""
    f0 = fi(b, last) if last else {}
    print("  fault:", c(a, "scopy fault badsha"), flush=True)
    wrote, got, secs, g = save_and_wait(a, b, a, "rsave menu sc_bad", "sc_bad", wait=5)
    ref = until(lambda: sc(b).get("refused", 0) > g0.get("refused", 0), 30, 0.5)
    g = sc(b)
    f1 = fi(b, last) if last else {}
    res(2, "wrong checksum: the guest refuses the copy", wrote and bool(ref) and g.get("done") == g0.get("done") and "checksum" in (g.get("lastRefusal") or ""),
        f"refused {g0.get('refused')}->{g.get('refused')} '{g.get('lastRefusal')}' done {g0.get('done')}->{g.get('done')}")
    res(2, "nothing written, nothing changed, no temp file", sorted(g.get("copies") or []) == sorted(g0.get("copies") or []) and f1.get("sha") == f0.get("sha") and not g.get("temps"),
        f"files {len(g.get('copies') or [])} (before {len(g0.get('copies') or [])}) temps {g.get('temps')}")
    wrote, got, secs, g = save_and_wait(a, b, a, "rsave menu sc_good", "sc_good")
    res(2, "the next save is copied again", wrote and got and same(fi(a, "sc_good"), fi(b, g.get("lastFile") or "?")), f"'{g.get('lastFile')}'")


def stage_mut():
    try:
        h0 = sc(a)
        feature(a, "savecopy", False)
        wrote, got, secs, g = save_and_wait(a, b, a, "rsave menu sc_mut1", "sc_mut1", wait=20)
        h1 = sc(a)
        res(3, "mutation savecopy off on the host: host saved, NO copy on the guest (red as expected)",
            wrote and not got and h1.get("hostSkipped", 0) == h0.get("hostSkipped", 0) + 1 and h1.get("hostSent") == h0.get("hostSent"),
            f"copy {got}; host skipped {h0.get('hostSkipped')}->{h1.get('hostSkipped')} sent {h0.get('hostSent')}->{h1.get('hostSent')}")
        feature(a, "savecopy", True)
        feature(b, "savecopy", False)
        g0 = sc(b)
        wrote, got, secs, g = save_and_wait(a, b, a, "rsave menu sc_mut2", "sc_mut2", wait=20)
        h2 = sc(a)
        res(3, "mutation savecopy off on the guest: sent, NOT written (red as expected)",
            wrote and not got and h2.get("hostSent", 0) == h1.get("hostSent", 0) + 1 and g.get("dropped", 0) == g0.get("dropped", 0) + 1
            and sorted(g.get("copies") or []) == sorted(g0.get("copies") or []) and not g.get("temps"),
            f"copy {got}; host sent {h1.get('hostSent')}->{h2.get('hostSent')}; guest dropped {g0.get('dropped')}->{g.get('dropped')} files {len(g.get('copies') or [])}")
    finally:
        feature(a, "savecopy", True)
        feature(b, "savecopy", True)
    wrote, got, secs, g = save_and_wait(a, b, a, "rsave menu sc_mut3", "sc_mut3")
    res(3, "savecopy on again: the same check is green", wrote and got and same(fi(a, "sc_mut3"), fi(b, g.get("lastFile") or "?")), f"'{g.get('lastFile')}' after {secs:.1f} s")


def role(d):
    return c(d, "rstop state").get("role")


def joined_as_guest(d):
    s, r = st(d), c(d, "rstop state")
    return s.get("scene") == "GameWorld" and not s.get("loading") and r.get("role") == "Guest" and r.get("connected") and c(d, "sims").get("puppets")


def runs(d, secs=6):
    t1 = clock(d)
    time.sleep(secs)
    t2 = clock(d)
    return t2 > t1, t1, t2


def rehost(row, name, t_save, mission, old_host, old_guest):
    """Both copies in the main menu without a co-op role. <old_guest> loads its copy like the load panel and hosts,
    <old_host> joins it."""
    f = fi(old_guest, name)
    probe = save_names(old_guest)
    res(row, "main menu: the copy is in the former guest's save list", f.get("listed") is True and f.get("header") is True and name in probe,
        f"'{name}' listed {f.get('listed')} (panel {f.get('panel')} cfg {f.get('cfg')}) header {f.get('header')} in the probe's list {name in probe} of {len(probe)}")
    m = Mark()
    loadlock.acquire("former guest loads its copy")
    try:
        print("  load:", c(old_guest, f"load {name}"), flush=True)
        time.sleep(3)
        end = time.time() + 300
        ok = False
        while time.time() < end:
            r = c(old_guest, "continue")
            s = st(old_guest)
            if r.get("ok") or (s.get("scene") == "GameWorld" and not s.get("loading")):
                ok = True
                break
            time.sleep(2)
    finally:
        loadlock.release("copy loaded")
    time.sleep(5)
    alone = st(old_guest)
    was = role(old_guest)
    res(row, "the former guest loads its copy from the menu: in the game, no co-op role", ok and alone.get("scene") == "GameWorld" and was == "Off", f"{alone} role {was}")
    if not ok:
        return False
    # host first: a game started without co-op has no mod world before that (clock and mission are read through the mod)
    h = c(old_guest, f"scopy host {PORT}")
    time.sleep(2)
    res(row, "the former guest hosts that game", role(old_guest) == "Host", f"{h.get('r')} port {h.get('port')} role {role(old_guest)}")
    if c(old_guest, "mpanel").get("flag"):
        c(old_guest, "mpanel toggle")
    t0 = clock(old_guest)
    moving, t1, t2 = runs(old_guest)
    if not moving:
        print("  clock stands, normal speed:", c(old_guest, "timecmd 3"), flush=True)
        moving, t1, t2 = runs(old_guest)
    mid = c(old_guest, "missionid").get("id")
    res(row, "it is the saved game: same mission, clock from the save and running", moving and mid == mission and t_save - 3 <= t0 <= t_save + 60,
        f"mission {mid} (host had {mission}) clock {t0:.1f} (saved at {t_save:.1f}) then {t1:.1f}->{t2:.1f}")
    loadlock.acquire("former host joins")
    try:
        print("  join:", c(old_host, "rjoin tcp"), flush=True)
        got = until(lambda: (call(old_host, "continue") or True) and joined_as_guest(old_host), 300, 3)
    finally:
        loadlock.release("joined")
    sent = m.since("B" if old_guest is b else "A", r"join: sent save")
    res(row, "the other side joins it: in the game as guest", bool(got) and bool(sent), f"{st(old_host)} role {role(old_host)} host log {sent[-1:]}")
    if not got:
        return False
    time.sleep(6)
    mh, h1, h2 = runs(old_guest, 5)
    mg, g1, g2 = runs(old_host, 5)
    res(row, "it runs: both clocks move, the guest's follows the host's", mh and mg and abs(clock(old_guest) - clock(old_host)) < 5,
        f"host {h1:.1f}->{h2:.1f} guest {g1:.1f}->{g2:.1f} now {clock(old_guest):.1f}/{clock(old_host):.1f}")
    # and the new guest gets its copy of a save there
    wrote, got2, secs, g = save_and_wait(old_guest, old_host, old_guest, "rsave menu sc_back", "sc_back")
    n = g.get("lastFile") or ""
    res(row, "a save in that game gives the new guest its own copy", wrote and got2 and bool(re.match(NAME_RE, n)) and same(fi(old_guest, "sc_back"), fi(old_host, n)), f"'{n}'")
    return True


def stage_rehost():
    # a last manual save: that is the copy the guest keeps
    t_save = clock(a)
    wrote, got, secs, g = save_and_wait(a, b, a, "rsave menu sc_final", "sc_final")
    name = g.get("lastFile") or ""
    fa, fb = fi(a, "sc_final"), fi(b, name)
    mission = c(a, "missionid").get("id")
    res(4, "the copy to host with (the last manual save)", wrote and got and same(fa, fb), f"'{name}' clock {t_save:.1f} mission {mission}")
    if not got:
        return
    os.makedirs(os.path.dirname(KEEP), exist_ok=True)
    with open(KEEP, "w", encoding="utf-8") as fh:
        json.dump({"name": name, "clock": t_save, "mission": mission, "sha": fb.get("sha"), "datSha": fb.get("datSha"), "pair": os.environ.get("DINAO_PAIR") or "1"}, fh)
    # both leave co-op and go to the main menu (guest first, like a player who leaves)
    print("  guest leaves:", c(b, "steamsim stop"), flush=True)
    time.sleep(3)
    if st(b).get("scene") == "GameWorld":
        print("  guest tomenu:", c(b, "tomenu"), flush=True)
    print("  host stops:", c(a, "steamsim stop"), flush=True)
    time.sleep(2)
    if st(a).get("scene") == "GameWorld":
        print("  host tomenu:", c(a, "tomenu"), flush=True)
    ok = menus(a, b)
    res(4, "both in the main menu, no co-op role", bool(ok) and role(a) == "Off" and role(b) == "Off", f"A {st(a)} {role(a)} B {st(b)} {role(b)}")
    if not ok:
        return
    time.sleep(4)
    rehost(4, name, t_save, mission, old_host=a, old_guest=b)


def stage_fresh():
    with open(KEEP, encoding="utf-8") as fh:
        k = json.load(fh)
    f = fi(b, k["name"])
    res(5, "fresh start: the copy of the earlier run is still there, unchanged", f.get("sha") == k["sha"] and f.get("datSha") == k["datSha"], f"'{k['name']}' {brief(f)}")
    print("  A leaves its command-line host role:", c(a, "steamsim stop"), flush=True)
    time.sleep(2)
    res(5, "both in the main menu, no co-op role", role(a) == "Off" and role(b) == "Off", f"A {role(a)} B {role(b)}")
    rehost(5, k["name"], k["clock"], k["mission"], old_host=a, old_guest=b)


# ---------------------------------------------------------------- main

if "fresh" in STAGES:
    a = wait_port(PA, 300)
    b = wait_port(PB, 300)
    joined = bool(menus(a, b))
    loadlock.release("both in the main menu", force=True)
    res(0, "both copies in the main menu", joined, f"A {st(a)} B {st(b)}")
else:
    a, b, joined = start(SAVE)
    loadlock.release("both in the game", force=True)
    res(0, "join", joined)
if not joined:
    finish()
try:
    time.sleep(6)
    for s in STAGES:
        t0 = time.time()
        print(f"---- stage {s}", flush=True)
        fn = globals().get(f"stage_{s}")
        if fn is None:
            res(0, f"stage {s}", False, "unknown stage")
            continue
        try:
            fn()
        except Dead:
            raise
        except Exception as ex:
            res(0, f"stage {s} ran", False, f"{type(ex).__name__}: {ex}")
        print(f"---- stage {s} took {time.time() - t0:.0f} s", flush=True)
    errs = [f"{k}: {ln[:200]}" for k in ("A", "B") for ln in lines(k) if re.search(r"ERROR|Exception", ln)]
    seh = [e for e in errs if "SEHException" in e]
    print(f"  INFO SEHException lines (counted only): {len(seh)}", flush=True)
    errs = [e for e in errs if e not in seh]
    res(0, "no mod errors in the logs (SEHException counted apart)", not errs, f"{len(errs)} {errs[:3]}")
    print("  save copy lines A:", [ln[20:200] for ln in lines("A") if "save copy" in ln][-14:], flush=True)
    print("  save copy lines B:", [ln[20:200] for ln in lines("B") if "save copy" in ln][-14:], flush=True)
except Dead as ex:
    res(0, "copies alive", False, str(ex))
finally:
    for is_a, name in list(TOGGLED):
        call(a if is_a else b, f"feature {name} on")
    call(a, "scopy fault off")
finish()
