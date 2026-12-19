"""z14x Steam join checks without Steam (REVIEW-STEAM-INSTALLER-0.4.1 S1-S7), copy A alone, role Off at the start.
The mod's Steam transport runs in SIM mode ("steamsim" test ops, TestApiSteam.cs): no Steam API call, no session, no
rich presence, no invite. Fake SteamIDs only (76561197960265729 and up, never a real account). Needs a z14x build and
DINAO_COOP_TESTMODE=1 like the other test copies.

Usage (one run at a time, test copies only):
  run-solotest.ps1 -Run ss1 -Dir <z14x bin dir> -Bot steamsim67.py -Save "<save name>" -BotArg all
  BotArg: all | comma list of stages: layout,code,nohost,timeout,abort,friends,s5,s7,mission
  The mission stage (S4) loads <save name>; Save "x" skips it (INFO line).

Stages and what each proves (every check can fail, see STEAM-Z14X.md "mutation note"):
  layout   S3  native layout check passes; StartCoop logs the same line in steam mode (checked in nohost)
  code     S1  a wrong code (typed or as Steam join request) starts nothing
  nohost   S1b/S2  host not there yet: no error at first; a SessionFailed for another id changes nothing; one for the
               host closes the session (sim close counted) and shows "Host nicht erreichbar"; the host answering clears it
  timeout  S1b/S2  no answer for the timeout -> the error shows; keepalives carry AutoRestartBrokenSession; a failing
               keepalive result is logged once per change, not once per keepalive
  abort    S1c/S6  ABBRECHEN (pressed like a click) -> role Off, no pump, no join runner, session closed; a new join
               works at once; a repeated StartCoop keeps one pump and one runner
  friends  S1a only a hosting friend gets BEITRETEN, the other row says "wartet nicht auf Mitspieler"; the button joins him
  s5       S5  host: a new guest after a lost link starts clean (half message, queued parts, new session number); a
               late part of an old peer session is dropped; a later message of the new session still assembles
  s7       S7  host file names: only the known plain names are written
  mission  S4  a Steam join request in a mission only stores the code and shows a notice; the join starts in the
               main menu
  z14z (REVIEW-Z14X):
  loopback A   a Steam socket pair inside copy A: 3 messages back through RecvBuf (persistent Il2CppStructArray) and Take;
               real Steam API on this PC, no session to anyone, no other account
  status   B   the native GetSessionConnectionInfo (flat export) 21 times for a fake id: state 0, no layout error
  joincheck S7 the guest refuses bad host save messages (name, data, files)
  layoutfail 8.3 a layout mismatch blocks host and join with "Steam-Co-op geht so nicht, Mod neu installieren."
  failstart N1 two setup failures: retried every 2 s, started after, reason logged once
  proto    N2  keepalive protocol: same / other / old build; menu text on guest and host page
  ufail    U   SessionFailed for the own peer drops queued parts and half messages, new own session
Output: "[#<stage> <check>] PASS|FAIL|INFO ...", end "==== N pass / M fail" (exit 1 on any FAIL)."""
import re
import sys
import time

from drv import wait_port
from pair67 import call

ROOT = "D:/coop-test/dinao-u67/A-rel/BepInEx"
LOGS = ("dinao_coop.log", "LogOutput.log")  # role Off writes only LogOutput; after the first StartCoop both
SAVE = sys.argv[1] if len(sys.argv) > 1 else "x"
ARG = (sys.argv[2] if len(sys.argv) > 2 else "all").strip() or "all"
ALL = ["layout", "loopback", "status", "code", "nohost", "timeout", "abort", "friends", "s5", "s7", "joincheck",
       "layoutfail", "failstart", "proto", "ufail", "mission"]
STAGES = ALL if ARG == "all" else [s.strip() for s in ARG.split(",") if s.strip()]
UNREACH = "Host nicht erreichbar (hostet er schon?)"
BLOCKED = "Steam-Co-op geht so nicht, Mod neu installieren."
OTHER = "Dein Freund hat einen anderen Mod-Stand."
# fake SteamIDs (individual account type, universe public): above the mod's 0x0110000100000000 code check
H1, H2, H3, H4, F1, F2, G1, G2 = (str(76561197960265729 + i) for i in range(8))
results = []
d = None


def res(stage, name, ok, info=""):
    ok = None if ok is None else bool(ok)
    results.append((stage, name, ok, info))
    word = "PASS" if ok is True else "FAIL" if ok is False else "INFO"
    print(f"[#{stage} {name}] {word} {info}"[:700], flush=True)
    return ok


def finish(extra=""):
    try:
        if d is not None:
            call(d, "steamsim stop")
            call(d, "steamsim off")
    except Exception:  # the summary must still be printed
        pass
    if extra:
        print(extra)
    npass = sum(1 for r in results if r[2] is True)
    nfail = sum(1 for r in results if r[2] is False)
    for stage, name, ok, info in results:
        if ok is False:
            print(f"   FAILED #{stage} {name}: {info}"[:300])
    print(f"==== {npass} pass / {nfail} fail", flush=True)
    sys.exit(0 if nfail == 0 else 1)


def c(cmd):
    r = call(d, cmd)
    if r.get("dead"):
        res("0", "copy A alive", False, f"probe socket closed on '{cmd}' (crash or quit)")
        finish()
    return r


def S(op):
    return c("steamsim " + op)


def state():
    return S("state")


def until(fn, secs, step=0.25):
    end = time.time() + secs
    while True:
        v = fn()
        if v or time.time() >= end:
            return v
        time.sleep(step)


def buttons(s):
    return [b for b in str(s.get("buttons", "")).split("|") if b]


def short(s, keys=("role", "connected", "connError", "errorVisible", "joinWaited", "pendingJoin", "status", "page",
                   "pumps", "runners", "failures", "simCloses", "kaLogs", "peer", "partial", "outbox", "assembled")):
    return {k: s.get(k) for k in keys if k in s}


class Mark:
    """Byte offsets of the mod's logs now; since() returns matching lines written after. dinao_coop.log is created on
    the first StartCoop (shorter than the mark: read it from the start)."""

    def __init__(self):
        self.at = {f: self._size(f) for f in LOGS}

    @staticmethod
    def _size(f):
        try:
            with open(f"{ROOT}/{f}", "rb") as h:
                h.seek(0, 2)
                return h.tell()
        except OSError:
            return 0

    def since(self, pat):
        """Matching lines of the first log that has any (the mod writes each line to both logs: count it once)."""
        for f in LOGS:
            try:
                with open(f"{ROOT}/{f}", "rb") as h:
                    h.seek(0, 2)
                    size = h.tell()
                    h.seek(self.at[f] if size >= self.at[f] else 0)
                    out = [ln for ln in h.read().decode("utf-8", errors="replace").splitlines() if re.search(pat, ln)]
            except OSError:
                out = []
            if out:
                return out
        return []

    def wait(self, pat, secs=6):
        return until(lambda: self.since(pat), secs, 0.3) or []


def to_off(stage):
    """Precondition of a stage: no co-op role (a stage before may have ended early)."""
    s = state()
    if s.get("role") != "Off":
        S("stop")
        s = until(lambda: (x := state()).get("role") == "Off" and x, 3) or state()
    return res(stage, "start: role Off", s.get("role") == "Off", str(short(s)))


def in_menu():
    s = c("status")
    return s.get("scene") == "MainMenu" and not s.get("loading")


# ---------------------------------------------------------------- stages

def st_layout():
    r = S("layout")
    res("layout", "S3 layout check ok (identity 136, message offsets 0/8/16)", r.get("layoutOk") is True, str(r.get("line", r))[:400])


def st_code():
    to_off("code")
    for typed in ("123", "abc", "76561197960265728x"):
        r = S("code " + typed)
        s = state()
        res("code", f"S1 typed code '{typed}' refused", r.get("join") == "bad code" and s.get("role") == "Off" and s.get("transport") == "none",
            f"join {r.get('join')}, {short(s, ('role', 'transport'))}")
    r = S("joinreq 123")
    s = state()
    res("code", "S1 Steam join request with a wrong code refused, nothing stored",
        r.get("result") == "bad code" and s.get("role") == "Off" and s.get("pendingJoin") == "", f"{r.get('result')}, {short(s, ('role', 'pendingJoin'))}")


def st_nohost():
    if not to_off("nohost"):
        return
    m = Mark()
    r = S(f"guest {H1} 60")
    s = state()
    res("nohost", "join started (sim guest, timeout 60 s)", r.get("join") == "ok" and s.get("role") == "Guest" and s.get("sim") is True
        and s.get("transport") == "SteamTransport" and s.get("peer") == H1, str(short(s, ("role", "sim", "transport", "peer"))))
    lay = m.wait(r"steam layout:.*-> layout ok", 6)
    res("nohost", "S3 StartCoop logs the layout line in steam mode", bool(lay), (lay or ["no 'steam layout: ... layout ok' line"])[-1][-200:])
    time.sleep(2.5)
    s = state()
    res("nohost", "host not there yet: no error, join page with ABBRECHEN", s.get("connected") is False and s.get("connError") == ""
        and not s.get("errorVisible") and s.get("page") is True and "ABBRECHEN" in buttons(s), str(short(s)))
    res("nohost", "S2 keepalives carry AutoRestartBrokenSession", (s.get("keepalives") or 0) >= 1 and s.get("kaAutoRestart") is True,
        f"keepalives {s.get('keepalives')}, flags {s.get('kaFlags')}")
    s0 = s
    s = S(f"failed {G1}")
    time.sleep(0.6)
    s = state()
    res("nohost", "SessionFailed for another SteamID: ignored", s.get("failures") == s0.get("failures") and s.get("simCloses") == s0.get("simCloses")
        and s.get("connError") == "", str(short(s, ("failures", "simCloses", "connError"))))
    m = Mark()
    S("failed")
    s = until(lambda: (x := state()).get("connError") == UNREACH and x.get("errorVisible") and x, 4) or state()
    res("nohost", "S2 SessionFailed for the host: session closed (sim close), failure counted", s.get("failures") == (s0.get("failures") or 0) + 1
        and s.get("simCloses") == (s0.get("simCloses") or 0) + 1 and "fake session failed" in str(s.get("lastFailure")),
        str(short(s, ("failures", "simCloses", "lastFailure"))))
    res("nohost", "S1b SessionFailed -> 'Host nicht erreichbar' on the join page at once", s.get("connError") == UNREACH and s.get("errorVisible") is True,
        str(short(s, ("connError", "errorVisible", "joinWaited"))))
    lg = m.wait(r"closed the failed session to " + H1, 6)
    res("nohost", "S2 log: closed the failed session, next send restarts it", bool(lg), (lg or ["no line"])[-1][-160:])
    lg = m.wait(r"not reachable \(session failed", 6)
    res("nohost", "S1b log: not reachable (session failed ...)", bool(lg), (lg or ["no line"])[-1][-160:])
    time.sleep(1.5)
    s = state()
    res("nohost", "S2 still trying after the failure (role Guest, keepalives go on)", s.get("role") == "Guest" and (s.get("keepalives") or 0) > (s0.get("keepalives") or 0),
        str(short(s, ("role", "keepalives"))))
    m = Mark()
    S("alive")
    s = until(lambda: (x := state()).get("connError") == "" and x.get("connected") and x, 4) or state()
    res("nohost", "host answers: connected, error gone", s.get("connected") is True and s.get("connError") == "" and not s.get("errorVisible")
        and (s.get("connection") or 0) >= 1, str(short(s, ("connected", "connection", "connError", "errorVisible"))))
    res("nohost", "log: the host answers now", bool(m.wait(r"join: the host answers now", 6)))
    r = S("abort")
    s = state()
    res("nohost", "end: abort -> role Off", r.get("abort") == "ok" and s.get("role") == "Off", str(short(s, ("role",))))


def st_timeout():
    if not to_off("timeout"):
        return
    m = Mark()
    r = S(f"guest {H2} 4")
    time.sleep(1.0)
    s = state()
    res("timeout", "1 s after the join: no error yet", r.get("join") == "ok" and s.get("connError") == "" and not s.get("errorVisible")
        and 0 <= s.get("joinWaited", -1) < 4, str(short(s, ("connError", "errorVisible", "joinWaited", "timeout"))))
    s = until(lambda: (x := state()).get("errorVisible") and x, 10) or state()
    res("timeout", "S1b no answer for 4 s -> 'Host nicht erreichbar' shown", s.get("connError") == UNREACH and s.get("errorVisible") is True
        and (s.get("joinWaited") or 0) >= 3.9, str(short(s, ("connError", "errorVisible", "joinWaited"))))
    lg = m.wait(r"not reachable \(no answer for 4 s\)", 6)
    res("timeout", "S1b log: not reachable (no answer for 4 s)", bool(lg), (lg or ["no line"])[-1][-160:])
    res("timeout", "S1b role stays Guest (still trying), ABBRECHEN shown", s.get("role") == "Guest" and "ABBRECHEN" in buttons(s), str(short(s, ("role", "page"))))
    # S2 keepalive result log: once per change
    s0 = state()
    m = Mark()
    S("kaerr NoConnection")
    time.sleep(3.5)
    s1 = state()
    res("timeout", "S2 failing keepalive logged once (3 keepalives later)", (s1.get("keepalives") or 0) >= (s0.get("keepalives") or 0) + 2
        and s1.get("kaLogs") == (s0.get("kaLogs") or 0) + 1, f"keepalives {s0.get('keepalives')}->{s1.get('keepalives')}, kaLogs {s0.get('kaLogs')}->{s1.get('kaLogs')}")
    time.sleep(3.0)
    s2 = state()
    res("timeout", "S2 same result again: no new log line", s2.get("kaLogs") == s1.get("kaLogs") and (s2.get("keepalives") or 0) > (s1.get("keepalives") or 0),
        f"kaLogs {s1.get('kaLogs')}->{s2.get('kaLogs')}, keepalives {s1.get('keepalives')}->{s2.get('keepalives')}")
    lg = m.since(r"steam keepalive: k_EResultNoConnection")
    res("timeout", "S2 log line 'steam keepalive: k_EResultNoConnection' exactly once", len(lg) == 1, f"{len(lg)} lines")
    S("kaerr OK")
    time.sleep(2.0)
    s3 = state()
    res("timeout", "S2 back to OK: logged once", s3.get("kaLogs") == (s2.get("kaLogs") or 0) + 1 and bool(m.wait(r"steam keepalive: OK again", 4)),
        f"kaLogs {s2.get('kaLogs')}->{s3.get('kaLogs')}")
    # left as a guest on purpose: the abort stage presses ABBRECHEN on this join (or starts its own)


def st_abort():
    s = state()
    if s.get("role") != "Guest":
        if not to_off("abort"):
            return
        r = S(f"guest {H2} 60")
        res("abort", "start: a sim join", r.get("join") == "ok", str(r))
        time.sleep(1.0)
    s0 = state()
    res("abort", "before: one pump, one join runner", s0.get("pumps") == 1 and s0.get("runners") == 1, str(short(s0, ("pumps", "runners"))))
    m = Mark()
    S("press ABBRECHEN")
    s = until(lambda: (x := state()).get("role") == "Off" and x, 4) or state()
    res("abort", "S1c ABBRECHEN (pressed like a click) -> role Off, Steam off", s.get("role") == "Off" and s.get("useSteam") is False
        and s.get("transport") == "none", str(short(s, ("role", "useSteam", "transport"))))
    res("abort", "S1c pump and join runner removed", s.get("pumps") == 0 and s.get("runners") == 0, str(short(s, ("pumps", "runners"))))
    s = until(lambda: (x := state()) and "ABBRECHEN" not in buttons(x) and "AKTUALISIEREN" in buttons(x) and x, 3) or state()
    res("abort", "S1c status 'Beitritt abgebrochen.', no error, friend list back", s.get("status") == "Beitritt abgebrochen." and s.get("connError") == ""
        and "ABBRECHEN" not in buttons(s) and "AKTUALISIEREN" in buttons(s), str(short(s, ("status", "connError", "page"))) + " " + str(buttons(s))[:200])
    lg = m.wait(r"steam transport: session to \d+ closed \(sim\)", 6)
    res("abort", "S1c the Steam session was closed", bool(lg) and bool(m.since(r"co-op stopped \(ABBRECHEN on the join page\)")), (lg or ["no close line"])[-1][-120:])
    r = S(f"guest {H3} 60")
    time.sleep(1.0)
    s = state()
    res("abort", "S1c a new join works right after", r.get("join") == "ok" and s.get("role") == "Guest" and s.get("peer") == H3
        and s.get("connError") == "" and 0 <= s.get("joinWaited", -1) < 3, str(short(s, ("role", "peer", "connError", "joinWaited"))))
    res("abort", "S1c new join: one pump, one join runner", s.get("pumps") == 1 and s.get("runners") == 1, str(short(s, ("pumps", "runners"))))
    m = Mark()
    s = S("restart")
    time.sleep(0.5)
    s = state()
    res("abort", "S6 repeated StartCoop: still one pump, one join runner", s.get("pumps") == 1 and s.get("runners") == 1, str(short(s, ("pumps", "runners"))))
    res("abort", "S6 the previous transport is closed", bool(m.wait(r"transport: closing the previous one", 6)) and bool(m.since(r"session to " + H3 + r" closed \(sim\)")))
    r = S("abort")
    res("abort", "end: abort -> role Off", r.get("abort") == "ok" and state().get("role") == "Off")
    r = S("abort")
    res("abort", "abort without a join: 'not joining'", r.get("abort") == "not joining", str(r))


def st_friends():
    if not to_off("friends"):
        return
    S(f"friends {F1}:host,{F2}:idle")
    S("open")
    s = until(lambda: (x := state()).get("page") and f"row:idle:{F2}" in buttons(x) and x, 4) or state()
    b = buttons(s)
    res("friends", "S1a both friends listed (host and idle row)", f"row:host:{F1}" in b and f"row:idle:{F2}" in b, str([x for x in b if x.startswith("row:")]))
    res("friends", "S1a exactly one BEITRETEN (only the hosting friend)", b.count("BEITRETEN") == 1, f"{b.count('BEITRETEN')} BEITRETEN")
    S("press BEITRETEN")
    s = until(lambda: (x := state()).get("role") == "Guest" and x, 4) or state()
    res("friends", "S1a BEITRETEN joins the hosting friend", s.get("role") == "Guest" and s.get("peer") == F1 and s.get("sim") is True,
        str(short(s, ("role", "peer", "sim"))))
    S("abort")
    S("friends off")


def st_s5():
    if not to_off("s5"):
        return
    m5 = Mark()
    r = S("host")
    s0 = state()
    res("s5", "sim host started", r.get("host") == "ok" and s0.get("role") == "Host" and s0.get("transport") == "SteamTransport", str(short(s0, ("role", "transport"))))
    s1 = S(f"request {G1}")
    res("s5", "first guest accepted, new session number", s1.get("peer") == G1 and s1.get("session") != s0.get("session"), f"{s0.get('session')} -> {s1.get('session')}")
    s = S(f"part 0x11111111 1 0 2 100")
    res("s5", "half message from guest 1 kept", s.get("partial") == 1 and s.get("peerSession") == "11111111" and s.get("connected") is True,
        str(short(s, ("partial", "peerSession", "connected"))))
    s = S(f"request {G2}")
    res("s5", "a second guest while guest 1 is connected: refused", s.get("peer") == G1 and s.get("partial") == 1, str(short(s, ("peer", "partial"))))
    s = until(lambda: (x := state()).get("connected") is False and x, 26, 1.0) or state()
    res("s5", "guest 1 lost (nothing for 20 s)", s.get("connected") is False, str(short(s, ("connected",))))
    sess = s.get("session")
    s = S(f"request {G2}")
    res("s5", "S5 new guest after the lost link: half message dropped, new session number", s.get("peer") == G2 and s.get("partial") == 0
        and s.get("session") != sess and s.get("peerSession") == "00000000", f"{short(s, ('peer', 'partial', 'peerSession'))} session {sess}->{s.get('session')}")
    S("hold on")
    s = S("send 1000000")
    res("s5", "1 MB queued as 3 parts (held)", s.get("sent") is True and s.get("outbox") == 3, str(short(s, ("outbox",))))
    oc, sess = s.get("outboxCleared") or 0, s.get("session")
    s = S(f"request {G2}")
    res("s5", "S5 same guest again after a lost link: queued parts of the old session dropped", s.get("outbox") == 0 and s.get("outboxCleared") == oc + 1
        and s.get("session") != sess, f"outbox {s.get('outbox')}, cleared {oc}->{s.get('outboxCleared')}, session {sess}->{s.get('session')}")
    S("hold off")
    pd = s.get("partsDropped") or 0
    s = S("part 0 1 0 1 5")
    res("s5", "part with session 0 dropped", s.get("partsDropped") == pd + 1, f"dropped {pd}->{s.get('partsDropped')}")
    s = S("part 0x22222222 1 2 2 5")
    res("s5", "part number >= parts dropped", s.get("partsDropped") == pd + 2 and s.get("partial") == 0, f"dropped {s.get('partsDropped')}")
    s = S("part 0x22222222 5 0 2 10")
    res("s5", "peer session 2: first half of message 5 kept", s.get("partial") == 1 and s.get("peerSession") == "22222222", str(short(s, ("partial", "peerSession"))))
    s = S("part 0x33333333 6 0 1 4")
    res("s5", "S5 peer session 3 starts: the half message of session 2 is dropped", s.get("partial") == 0 and s.get("peerSession") == "33333333",
        str(short(s, ("partial", "peerSession"))))
    a0, pd = s.get("assembled") or 0, s.get("partsDropped") or 0
    s = S("part 0x22222222 5 1 2 10")
    res("s5", "S5 late part of the old session 2: dropped, session 3 stays", s.get("partsDropped") == pd + 1 and s.get("peerSession") == "33333333"
        and s.get("assembled") == a0 and s.get("partial") == 0, str(short(s, ("partsDropped", "peerSession", "assembled", "partial"))))
    S("part 0x33333333 7 0 2 12")
    s = S("part 0x33333333 7 1 2 8")
    res("s5", "S5 a 2-part message of session 3 still assembles (20 bytes)", s.get("assembled") == a0 + 1 and s.get("lastAssembledLen") == 20
        and s.get("partial") == 0, str(short(s, ("assembled", "lastAssembledLen", "partial"))))
    lg = m5.since(r"reliable part dropped \(")
    res("s5", "N2 first dropped part logged once with reason and header, the rest only counted", len(lg) == 1
        and "further drops are counted only" in lg[0] and "session 00000000" in lg[0], f"{len(lg)} lines: " + (lg[0][-220:] if lg else ""))
    r = S("stop")
    res("s5", "end: host stopped", r.get("role") == "Off", str(r))


def st_s7():
    want = {"coop_session": True, "coop_session.dat": True, "../coop_session": False, "..\\coop_session": False,
            "C:\\x\\coop_session": False, "evil.dll": False, "": False}
    r = S("savename x")
    if r.get("safe") is not None:
        for name, ok in want.items():
            r = S(("savename " + name).rstrip())
            res("s7", f"S7 host file name '{name}' -> {'written' if ok else 'refused'}", r.get("safe") is ok, str(r))
    else:
        res("s7", "savename op", False, str(r))


def st_mission():
    if SAVE in ("", "x"):
        res("mission", "S4 skipped (no save name given)", None)
        return
    if not to_off("mission"):
        return
    until(lambda: c("saves").get("ok"), 120, 2)
    r = c(f"load {SAVE}")
    res("mission", f"load '{SAVE}'", r.get("ok", True) and not r.get("error"), str(r)[:200])
    end = time.time() + 240
    while time.time() < end:
        rc = c("continue")
        s = c("status")
        if rc.get("ok") or (s.get("scene") == "GameWorld" and not s.get("loading")):
            break
        time.sleep(2)
    ok = until(lambda: (x := c("status")).get("scene") == "GameWorld" and not x.get("loading"), 120, 2)
    res("mission", "in the mission (GameWorld)", ok, str({k: c("status").get(k) for k in ("scene", "loading")}))
    if not ok:
        return
    time.sleep(3)
    m = Mark()
    r = S(f"joinreq {H4}")
    s = state()
    res("mission", "S4 Steam join request in a mission: only stored", r.get("result") == "pending" and s.get("role") == "Off"
        and s.get("pendingJoin") == H4 and s.get("transport") == "none", f"{r.get('result')}, {short(s, ('role', 'pendingJoin', 'transport'))}")
    s = until(lambda: (x := state()) and any(b.startswith("notice:Beitritt vorgemerkt") for b in buttons(x)) and x, 3) or state()
    res("mission", "S4 notice 'Beitritt vorgemerkt ...' shown", any(b.startswith("notice:Beitritt vorgemerkt") for b in buttons(s)),
        str([b for b in buttons(s) if b.startswith("notice:")]))
    res("mission", "S4 log: stored, starts in the main menu", bool(m.wait(r"steam join request for host " + H4 + r" stored", 6)))
    time.sleep(5)
    s = state()
    res("mission", "S4 5 s later: still in the mission, no join", s.get("role") == "Off" and s.get("scene") == "GameWorld" and s.get("pendingJoin") == H4,
        str(short(s, ("role", "scene", "pendingJoin"))))
    r2 = S(f"joinreq {H4}x")
    res("mission", "S4 a wrong code in a mission: refused, the stored one stays", r2.get("result") == "bad code" and state().get("pendingJoin") == H4, str(r2))
    end = time.time() + 20
    while True:
        r = c("tomenu")
        if "UIViewManager.QuitToMenu" in str(r.get("error") or "") and time.time() < end:
            time.sleep(1)  # right after a load the game UI may not exist yet (fparity67 tomenu)
            continue
        break
    res("mission", "tomenu", not r.get("error"), str(r)[:200])
    s = until(lambda: (x := state()).get("role") == "Guest" and x, 150, 1.0) or state()
    res("mission", "S4 main menu reached: the stored join starts", s.get("role") == "Guest" and s.get("scene") == "MainMenu" and s.get("peer") == H4
        and s.get("pendingJoin") == "", str(short(s, ("role", "scene", "peer", "pendingJoin"))))
    res("mission", "S4 join page open with ABBRECHEN", s.get("page") is True and until(lambda: "ABBRECHEN" in buttons(state()), 3),
        str(short(s, ("page",))))
    res("mission", "S4 log: main menu reached, join ok", bool(m.wait(r"steam join request for host " + H4 + r": main menu reached, join ok", 6)))
    S("abort")


def blocked_shown():
    return until(lambda: (x := state()) and any(b.startswith("error:" + BLOCKED) for b in buttons(x)) and x, 3)


def st_loopback():
    """A: the receive path (persistent Il2CppStructArray + Take) through a real Steam socket pair inside copy A."""
    m = Mark()
    r = S("loopback")
    res("loopback", "A loopback verdict Ok (keepalive, 113 B and 70000 B back through RecvBuf/Take)", r.get("verdict") == "Ok", str(r.get("line", r))[:400])
    res("loopback", "A all 3 messages back, bytes the same, no empty pointer", r.get("received") == 3 and r.get("bytesOk") is True
        and r.get("emptyPointers") == 0 and r.get("empty_total") == 0, str({k: r.get(k) for k in ("received", "bytesOk", "emptyPointers", "empty_total")}))
    res("loopback", "N2 keepalive carries protocol 2", r.get("protocol") == 2, str(r.get("protocol")))
    res("loopback", "identity layout (type 16 at 0, id at 8) as the raw callback reads expect", r.get("identityOk") is True, str(r.get("identityType")))
    res("loopback", "B status on a real connection: Connected, send rate > 0 (native struct offsets)", r.get("statusOk") is True,
        str({k: r.get(k) for k in ("statusState", "statusRate", "statusPending", "statusNote")}))
    lg = m.wait(r"steam loopback:.*-> ok", 6)
    res("loopback", "log: 'steam loopback: ... -> ok'", bool(lg), (lg or ["no line"])[-1][-200:])
    s = state()
    res("loopback", "state: loopback Ok, still role Off, copy alive", s.get("loopback") == "Ok" and s.get("role") == "Off", str(short(s, ("loopback", "role", "emptyPointers"))))


def st_status():
    """B: the native GetSessionConnectionInfo call (flat C export, own buffers) instead of the interop wrapper."""
    r0 = S("status")
    res("status", "B native session status available", r0.get("available") is True and r0.get("native") is True, str(r0)[:300])
    for _ in range(20):
        r = S("status")
    res("status", "B 21 calls for a fake id: state 0 (no session), no layout error, copy alive", r.get("state") == 0 and r.get("layoutErrors") == 0
        and (r.get("calls") or 0) >= (r0.get("calls") or 0) + 20 and r.get("native") is True, str({k: r.get(k) for k in ("state", "calls", "layoutErrors", "text")}))
    s = state()
    res("status", "B still role Off afterwards (no stack damage seen)", s.get("role") == "Off", str(short(s, ("role", "nativeState"))))


def st_layoutfail():
    """8.3: a layout mismatch starts no Steam transport and tells the player to reinstall."""
    if not to_off("layoutfail"):
        return
    S("layoutfail on")
    m = Mark()
    r = S(f"guest {H1} 60")
    s = state()
    res("layoutfail", "8.3 join with a layout mismatch: role Off, no transport", s.get("role") == "Off" and s.get("transport") == "none"
        and s.get("steamBlocked") == BLOCKED, f"join {r.get('join')}, " + str(short(s, ("role", "transport", "steamBlocked"))))
    s = blocked_shown() or state()
    res("layoutfail", "8.3 menu shows 'Steam-Co-op geht so nicht, Mod neu installieren.'", any(b.startswith("error:" + BLOCKED) for b in buttons(s)),
        str([b for b in buttons(s) if b.startswith("error:") or b.startswith("notice:")])[:300])
    lg = m.wait(r"steam co-op blocked: layout mismatch", 6)
    res("layoutfail", "8.3 log: steam co-op blocked: layout mismatch", bool(lg), (lg or ["no line"])[-1][-200:])
    res("layoutfail", "8.3 no Steam transport line after the block", not m.since(r"steam transport: (SIM|I am)"), str(m.since(r"steam transport: (SIM|I am)"))[:200])
    r = S("host")
    s = state()
    res("layoutfail", "8.3 host with a layout mismatch: role Off, blocked", s.get("role") == "Off" and s.get("transport") == "none"
        and s.get("steamBlocked") == BLOCKED, f"host {r.get('host')}, " + str(short(s, ("role", "transport", "steamBlocked"))))
    S("layoutfail off")
    r = S(f"guest {H1} 60")
    s = state()
    res("layoutfail", "layout ok again: the join starts, block text gone", s.get("role") == "Guest" and s.get("transport") == "SteamTransport"
        and s.get("steamBlocked") == "", f"join {r.get('join')}, " + str(short(s, ("role", "transport", "steamBlocked"))))
    S("abort")


def st_failstart():
    """N1: a setup failure does not leave a half started transport; it retries every 2 s."""
    if not to_off("failstart"):
        return
    S("failstart 2")
    m = Mark()
    r = S(f"guest {H1} 60")
    lg = m.wait(r"steam transport: setup ok after 2 failed tries", 12)
    s = state()
    res("failstart", "N1 two setup failures, then started", bool(lg) and s.get("started") is True and s.get("startFailures") == 2
        and s.get("role") == "Guest", str(short(s, ("role", "started", "startFailures"))) + " " + (lg or ["no 'setup ok' line"])[-1][-120:])
    fl = m.since(r"setup failed \(.*test: setup failure.*trying again every 2 s")
    res("failstart", "N1 the failure reason logged once, not per try", len(fl) == 1, f"{len(fl)} lines")
    sm = m.since(r"steam transport: SIM ")
    res("failstart", "N1 the setup line comes once, after the failures", len(sm) == 1, f"{len(sm)} lines")
    time.sleep(1.5)
    s = state()
    res("failstart", "N1 keepalives go out after the late start", (s.get("keepalives") or 0) >= 1, str(short(s, ("keepalives",))))
    S("abort")
    S("failstart 0")


def st_proto():
    """N2: the keepalive carries a protocol number; another build is named in log and menu."""
    if not to_off("proto"):
        return
    r = S(f"guest {H1} 60")
    m = Mark()
    s = S("ka 2")
    res("proto", "N2 same protocol: no mismatch", s.get("peerProtocol") == 2 and s.get("protocolMismatch") is False and s.get("connected") is True,
        str(short(s, ("peerProtocol", "protocolMismatch", "connected"))))
    res("proto", "N2 log: same protocol (2)", bool(m.wait(r"the other player runs the same protocol \(2\)", 4)))
    s = until(lambda: (x := state()) and any(b.startswith("error:") for b in buttons(x)) and x, 1.5) or state()
    res("proto", "N2 same protocol: no error in the menu", not any(b.startswith("error:") for b in buttons(s)), str([b for b in buttons(s) if b.startswith("error:")]))
    s = S("ka 3")
    res("proto", "N2 protocol 3: mismatch", s.get("peerProtocol") == 3 and s.get("protocolMismatch") is True, str(short(s, ("peerProtocol", "protocolMismatch"))))
    lg = m.wait(r"another co-op build \(protocol 3, mine 2\)", 4)
    res("proto", "N2 log names both protocols", bool(lg), (lg or ["no line"])[-1][-200:])
    s = until(lambda: (x := state()) and any(b.startswith("error:" + OTHER) for b in buttons(x)) and x, 3) or state()
    res("proto", "N2 guest page: 'Dein Freund hat einen anderen Mod-Stand ...'", any(b.startswith("error:" + OTHER) for b in buttons(s)),
        str([b for b in buttons(s) if b.startswith("error:")])[:300])
    s = S("ka old")
    res("proto", "N2 keepalive of a build before z14z: protocol 0, mismatch", s.get("peerProtocol") == 0 and s.get("protocolMismatch") is True,
        str(short(s, ("peerProtocol", "protocolMismatch"))))
    S("abort")
    if not to_off("proto"):
        return
    S("host")
    S(f"request {G1}")
    S("ka 0")
    s = S("ka 3")
    s = until(lambda: (x := state()) and any(b.startswith("error:" + OTHER) for b in buttons(x)) and x, 3) or state()
    res("proto", "N2 host page: mismatch text too", s.get("protocolMismatch") is True and any(b.startswith("error:" + OTHER) for b in buttons(s)),
        str(short(s, ("peerProtocol", "protocolMismatch"))) + " " + str([b for b in buttons(s) if b.startswith("error:")])[:200])
    S("stop")


def st_joincheck():
    """S7 rest: the guest refuses a host save message with a bad name, missing data or missing files; nothing is written."""
    r = S("joincheck")
    res("joincheck", "S7 every case accepted or refused as expected", r.get("allAsExpected") is True,
        str({k: v for k, v in r.items() if isinstance(v, dict)})[:600])


def st_ufail():
    """U: a SessionFailed for the own peer drops what belonged to the dead session (queued parts, half messages)."""
    if not to_off("ufail"):
        return
    S("host")
    S(f"request {G1}")
    s = S("part 0x11111111 1 0 2 100")
    res("ufail", "guest 1: half message kept", s.get("partial") == 1 and s.get("connected") is True, str(short(s, ("partial", "connected"))))
    S("hold on")
    s0 = S("send 1000000")
    res("ufail", "1 MB queued as 3 parts (held)", s0.get("outbox") == 3, str(short(s0, ("outbox",))))
    m = Mark()
    S(f"failed {G1}")
    S("hold off")
    s = until(lambda: (x := state()).get("connected") is False and x, 3) or state()
    res("ufail", "U SessionFailed for the guest: link lost, parts and half message dropped, peer session reset, new own session",
        s.get("connected") is False and s.get("outbox") == 0 and s.get("partial") == 0 and s.get("peerSession") == "00000000"
        and s.get("session") != s0.get("session") and s.get("outboxCleared") == (s0.get("outboxCleared") or 0) + 1,
        f"{short(s, ('connected', 'outbox', 'partial', 'peerSession'))} session {s0.get('session')}->{s.get('session')} cleared {s0.get('outboxCleared')}->{s.get('outboxCleared')}")
    lg = m.wait(r"closed the failed session to " + G1 + r" .*3 queued parts and 1 half messages dropped", 6)
    res("ufail", "U log: what was dropped", bool(lg), (lg or ["no line"])[-1][-220:])
    lg = m.wait(r"peer lost \(session failed\)", 6)
    res("ufail", "U log: peer lost (session failed)", bool(lg), (lg or ["no line"])[-1][-120:])
    s = S("part 0x11111111 2 0 1 7")
    res("ufail", "U the guest keeps its session: its next message is taken", s.get("peerSession") == "11111111" and s.get("connected") is True,
        str(short(s, ("peerSession", "connected", "assembled", "partsDropped"))))
    S("stop")


STAGE_FN = {"layout": st_layout, "code": st_code, "nohost": st_nohost, "timeout": st_timeout, "abort": st_abort,
            "friends": st_friends, "s5": st_s5, "s7": st_s7, "mission": st_mission, "loopback": st_loopback,
            "status": st_status, "layoutfail": st_layoutfail, "failstart": st_failstart, "proto": st_proto,
            "joincheck": st_joincheck, "ufail": st_ufail}

if __name__ == "__main__":
    bad = [s for s in STAGES if s not in STAGE_FN]
    if bad:
        raise SystemExit(f"unknown stage(s) {bad}; known: {ALL}")
    d = wait_port(47811, 300)
    ok = until(in_menu, 240, 2)
    res("0", "main menu reached", ok, str({k: c("status").get(k) for k in ("scene", "loading")}))
    if not ok:
        finish()
    time.sleep(3)
    s = S("state")
    if not s.get("ok"):
        res("0", "steamsim available (z14x build, DINAO_COOP_TESTMODE=1)", False, str(s)[:200])
        finish()
    res("0", "steamsim available, role Off at the start", s.get("role") == "Off", str(short(s, ("role", "sim", "scene"))))
    if s.get("role") != "Off":
        finish()
    for name in STAGES:
        print(f"---- stage {name}", flush=True)
        try:
            STAGE_FN[name]()
        except SystemExit:
            raise
        except Exception as e:  # one broken stage must not hide the others
            res(name, "stage ran through", False, f"{type(e).__name__}: {e}")
    s = S("off")
    s = state()
    res("0", "end: role Off, sim off", s.get("role") == "Off" and s.get("sim") is False, str(short(s, ("role", "sim"))))
    finish()
