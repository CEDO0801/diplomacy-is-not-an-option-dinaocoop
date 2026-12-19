"""0.4.1 step 4: real Steam run on one PC. A = host on the owner's Steam (-coop host -coopnet steam), B = guest in the
Sandboxie box Steam2 (-coop guest -coopsteam <A id>). run-steamreal.ps1 starts/restarts the copies; this bot checks.
  first <save>  : A loads the save, B joins over Steam relay, sync checks, Steam state + log lines of both copies
  again <n>     : B was killed and started again in the box: rejoin, sync checks, session lines on A
Test copies only. Prints 'RESULT <mode> PASS|FAIL'."""
import os
import re
import sys
import time

import pair67
from drv import wait_port
from pair67 import call, economy, st
from sync_check import check

LOG_A = r"D:\coop-test\dinao-u67\A-rel\BepInEx\dinao_coop.log"
LOG_B = os.path.expandvars(r"D:\Sandbox\%USERNAME%\Steam2\drive\D\coop-test\dinao-u67\B-rel\BepInEx\dinao_coop.log")
results = []


def res(name, ok, info=""):
    results.append(ok)
    print(f"{'PASS' if ok else 'FAIL'}  {name}  {info}")


def lines(path, pat):
    try:
        with open(path, "rb") as h:
            txt = h.read().decode("utf-8", errors="replace")
    except OSError:
        return []
    return [ln for ln in txt.splitlines() if re.search(pat, ln)]


def ss(d):
    s = call(d, "steamsim state")
    return s if s.get("ok") else {"error": s.get("error", s)}


def short(s):
    return {k: s.get(k) for k in ("role", "transport", "sim", "connected", "connection", "failures", "session", "peerSession",
                                  "peerProtocol", "protocolMismatch", "emptyPointers", "partsDropped", "loopback", "nativeState")}


def sync_round(a, b, label):
    ok_all = True
    for i in range(3):
        good, line, _ = check(a, b, f"{label} live {i + 1}")
        print("   ", line)
        ok_all &= good
        time.sleep(10)
    call(a, "timecmd 2")  # pause (speed button 2, as accept67): both stand, compare directly
    time.sleep(6)
    good, line, _ = check(a, b, f"{label} paused", exact=True)
    print("   ", line)
    ok_all &= good
    ea, _ = economy(a)
    eb, _ = economy(b)
    res(f"{label}: resources the same while paused", ea == eb and bool(ea), f"A {ea} B {eb}" if ea != eb else str(ea)[:160])
    call(a, "timecmd 3")
    time.sleep(3)
    res(f"{label}: unit sync (3 live + 1 paused census)", ok_all)


def steam_state(a, b, label):
    sa, sb = ss(a), ss(b)
    print(f"    A {short(sa)}")
    print(f"    B {short(sb)}")
    res(f"{label}: A host on the real Steam transport (not sim), connected", sa.get("role") == "Host" and sa.get("transport") == "SteamTransport"
        and sa.get("sim") is False and sa.get("connected") is True)
    res(f"{label}: B guest on the real Steam transport (not sim), connected", sb.get("role") == "Guest" and sb.get("transport") == "SteamTransport"
        and sb.get("sim") is False and sb.get("connected") is True)
    res(f"{label}: same protocol both ways, no mismatch", sa.get("peerProtocol") == 2 and sb.get("peerProtocol") == 2
        and not sa.get("protocolMismatch") and not sb.get("protocolMismatch"), f"A {sa.get('peerProtocol')} B {sb.get('peerProtocol')}")
    res(f"{label}: A fix: no empty receive pointer on either copy", sa.get("emptyPointers") == 0 and sb.get("emptyPointers") == 0,
        f"A {sa.get('emptyPointers')} B {sb.get('emptyPointers')}")
    res(f"{label}: loopback self-test Ok on both copies", sa.get("loopback") == "Ok" and sb.get("loopback") == "Ok",
        f"A {sa.get('loopback')} B {sb.get('loopback')}")
    na, nb = str(sa.get("nativeState", "")), str(sb.get("nativeState", ""))
    res(f"{label}: B fix: native GetSessionConnectionInfo reads the live session as Connected on both (send rate > 0 is checked inside)",
        all(x.startswith("session ") and "_Connected," in x for x in (na, nb)), f"A '{na}' B '{nb}'")
    return sa, sb


def log_checks(label):
    for who, path in (("A", LOG_A), ("B", LOG_B)):
        me = lines(path, r"steam transport: I am \d+")
        res(f"{label}: {who} log 'steam transport: I am ...' (real Steam id, not SIM)", bool(me) and not lines(path, r"steam transport: SIM"),
            re.sub(r"\d{17}", "<id>", me[-1][-90:]) if me else "no line")
        lb = lines(path, r"steam loopback:")
        res(f"{label}: {who} log 'steam loopback: ... -> ok'", bool(lb) and "-> ok" in lb[-1], lb[-1][-160:] if lb else "no line")
        con = lines(path, r"steam transport: connected to")
        res(f"{label}: {who} log 'connected to <peer>'", bool(con), f"{len(con)} lines")
        pr = lines(path, r"same protocol \(2\)")
        res(f"{label}: {who} log 'the other player runs the same protocol (2)'", bool(pr), f"{len(pr)} lines")
        stl = lines(path, r"steam status:")
        res(f"{label}: {who} log 'steam status: ... (native call)' without layout difference", bool(stl) and not lines(path, r"native layout differs"),
            stl[-1][-140:] if stl else "no line")
        bad = lines(path, r"without pointer|steam co-op blocked|steam send failed|another co-op build|layout: check failed")
        res(f"{label}: {who} log has no empty-pointer / blocked / send-failed / mismatch line", not bad, bad[0][-160:] if bad else "")


def in_game(b, secs=300):
    t0 = time.time()
    last = None
    while time.time() < t0 + secs:
        sb = st(b)
        if sb != last:
            print(f"  B t+{time.time() - t0:4.0f}s {sb}")
            last = sb
        if sb.get("dead"):
            return False
        if sb["scene"] == "GameWorld" and not sb["loading"] and (sb["timeScale"] or 0) > 0:
            print(f"guest in the game after {time.time() - t0:.0f} s")
            return True
        if sb["loading"]:
            call(b, "continue")
        time.sleep(3)
    return False


mode = sys.argv[1]
if mode == "first":
    a, b, joined = pair67.start(sys.argv[2])
    res("first: guest B (Steam2 box) joined host A over Steam", joined)
    if joined:
        time.sleep(20)
        steam_state(a, b, "first")
        sync_round(a, b, "first")
        log_checks("first")
else:
    n = sys.argv[2]
    a = wait_port(47811, 30)
    sa0 = ss(a)
    print(f"    A before the rejoin: {short(sa0)}")
    b = wait_port(47812, 300)
    joined = in_game(b)
    res(f"rejoin {n}: B started again in the box and back in the game", joined)
    if joined:
        time.sleep(20)
        sa, sb = steam_state(a, b, f"rejoin {n}")
        res(f"rejoin {n}: A counts a new connection (was {sa0.get('connection')}, now {sa.get('connection')})",
            (sa.get("connection") or 0) > (sa0.get("connection") or 0))
        sync_round(a, b, f"rejoin {n}")
        log_checks(f"rejoin {n}")
        sess = lines(LOG_A, r"steam transport: (accepted session|new session|peer session|closed the failed session|session failed)")
        print(f"    A session lines so far: {len(sess)}")
        for ln in sess[-6:]:
            print("     ", re.sub(r"\d{17}", "<id>", ln[-200:]))
print(f"RESULT {mode} {'PASS' if results and all(results) else 'FAIL'} ({sum(results)}/{len(results)})")
