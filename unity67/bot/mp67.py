"""0.4.0 diagnosis: the host's UIState.missionPanelOpened is True after a new endless/sandbox start (en8, sbn4), which
blocks the host's pings (PartnerView.WindowOpen). Is the mission panel a full-screen window or a side panel a player keeps
open? Reports the panel's flag/size and takes in-game screenshots (own window only) with the panel open and closed.
Usage: mp67.py <save>"""
import sys
import time

from pair67 import call, start

SAVE = sys.argv[1] if len(sys.argv) > 1 else "endless:-9"
a, b, joined = start(SAVE)
print("[join]", "PASS" if joined else "FAIL")
time.sleep(6)
for who, d in (("host", a), ("guest", b)):
    print(f"{who} uistate:", call(d, "uistate"))
    print(f"{who} mpanel:", call(d, "mpanel"))
print("host shot open:", call(a, "shot mp-host-1"))
print("guest shot:", call(b, "shot mp-guest-1"))
time.sleep(1)
print("host toggle:", call(a, "mpanel toggle"))
time.sleep(2)
print("host mpanel after toggle:", call(a, "mpanel"))
print("host uistate after toggle:", call(a, "uistate"))
print("host shot toggled:", call(a, "shot mp-host-2"))
time.sleep(1)
print("host toggle back:", call(a, "mpanel toggle"))
time.sleep(2)
print("host mpanel after 2nd toggle:", call(a, "mpanel"))
print("host shot toggled back:", call(a, "shot mp-host-3"))
time.sleep(1)
print("results: diag done")
