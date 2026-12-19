"""0.4.1 launch settings per copy: DINAO_COOP_OFF (#111) and -cooprate (#17). Host A + guest B over TCP.
Run with run-fpair.ps1, which sets the env var / extra argument for ONE copy only:
  run-fpair.ps1 -Bot fsessoff67.py -OffB netlist -ArgsA cooprate=100 -ArgsB cooprate=10 -BotArg "netlist:100:64"
  run-fpair.ps1 -Bot fsessoff67.py -BotArg "none:2048:2048"          (control run: nothing off, default rate)
BotArg "<feature off on B or none>:<expected rateKB A>:<expected rateKB B>".
#111 netlist off on B: B's off list and first log line say so, B answers no rtt pings -> the host's rtt stays -1 and
     the host writes no rtt/traffic lines; A (not switched off) still has netlist on. Control run: rtt > 0 on both.
#17  -cooprate N: rateKB = max(64, N) on that copy. The limit itself is used only by the Steam transport
     (SendRateMin); over TCP it changes nothing, so only the parsed value is checked here (throttle = human test).
Test copies only (probe ports 47811/47812)."""
import re
import sys
import time

from fsesslib67 import Mark, call, dead, finish, lines, res, ss, st
from pair67 import start

SAVE = sys.argv[1] if len(sys.argv) > 1 else "City of Joy, mission start"
ARG = (sys.argv[2] if len(sys.argv) > 2 else "none:2048:2048").split(":")
OFF = "" if ARG[0] in ("none", "x", "") else ARG[0]
RATE_A = int(ARG[1]) if len(ARG) > 1 else 2048
RATE_B = int(ARG[2]) if len(ARG) > 2 else 2048

a, b, joined = start(SAVE)
res("111", "guest joined the host's game", joined, f"host {st(a)} guest {st(b)}")
if not joined:
    dead(("A", a), ("B", b))
    finish()
sa, sb = ss(a), ss(b)
print("A sessstate:", sa)
print("B sessstate:", sb)
first = {c: next((ln for ln in lines(c) if "DINAO Coop" in ln and "role=" in ln), "") for c in "AB"}
print("first lines:", first)

# ---------------------------------------------------------------- #17 rate
res("17", f"host rateKB = {RATE_A}", sa.get("rateKB") == RATE_A, f"got {sa.get('rateKB')}")
res("17", f"guest rateKB = {RATE_B}", sb.get("rateKB") == RATE_B, f"got {sb.get('rateKB')}")
res("17", "rate limit has no effect over TCP (Steam transport only)", None, f"transport {sa.get('transport')}")

# ---------------------------------------------------------------- #111 feature off on B only
offb = [x for x in str(sb.get("off", "")).replace(" ", "").split(",") if x]
offa = [x for x in str(sa.get("off", "")).replace(" ", "").split(",") if x]
if OFF:
    res("111", f"B off list has {OFF}", OFF in offb, f"B off {offb}")
    res("111", f"B first log line says off={OFF}", re.search(r"off=\S*" + re.escape(OFF), first["B"]) is not None, first["B"][-120:])
    res("111", "A not switched off (env var for one copy only)", OFF not in offa, f"A off {offa}")
else:
    res("111", "control: nothing off on both", not offa and not offb, f"A {offa} B {offb}")

m0 = Mark()
time.sleep(40)
sa, sb = ss(a), ss(b)
rtt_a = m0.since("A", r"\brtt [\d]+ ms")
rtt_b = m0.since("B", r"\brtt [\d]+ ms")
trf_a = m0.since("A", r"traffic secs=")
print(f"after 40 s: A rtt {sa.get('rtt')} lines {len(rtt_a)} traffic {len(trf_a)}; B rtt {sb.get('rtt')} lines {len(rtt_b)}")
if OFF == "netlist":
    res("111", "B netlistOn false, A netlistOn true", sb.get("netlistOn") is False and sa.get("netlistOn") is True)
    res("111", "host gets no rtt answer from B (rtt stays -1)", (sa.get("rtt") or 0) < 0, f"A rtt {sa.get('rtt')}")
    res("111", "no rtt/traffic lines from the switched-off link", not rtt_a and not trf_a and not rtt_b,
        f"A rtt {len(rtt_a)} traffic {len(trf_a)}, B rtt {len(rtt_b)}")
elif not OFF:
    res("111", "control: rtt measured on both", (sa.get("rtt") or -1) > 0 and (sb.get("rtt") or -1) > 0, f"A {sa.get('rtt')} B {sb.get('rtt')}")
    res("111", "control: rtt and traffic lines on the host", bool(rtt_a) and bool(trf_a), f"rtt {len(rtt_a)} traffic {len(trf_a)}")
else:
    res("111", f"{OFF} off: behaviour check not built into this bot", None, "only the off list and the first line are checked")
res("111", "game runs with the feature off", sa.get("connected") is True and sb.get("connected") is True and st(b).get("scene") == "GameWorld",
    f"A {st(a)} B {st(b)}")
dead(("A", a), ("B", b))
finish()
