"""0.2.9 playtest #2: a coming wave was shown on the host's minimap, not on the guest's. The host's next wave is
brought forward; while it walks, the guest's minimap must show a wave marker like the host's.
A host, B guest (tcp). Arg: save (default "endless:-9": endless has real waves)."""
import sys, time
from start_pair import start
save = sys.argv[1] if len(sys.argv) > 1 else "endless:-9"
a, b = start(save); res = {}
a.cmd("timecmd 3")
a.cmd("fortify 50000")  # the bot does not defend: keep the castle standing while the wave walks
wt = a.cmd("wavetable"); print("waves", wt.get("n"), wt.get("list", "")[:120])
if wt.get("n"):  # a mission with a wave table: bring the next wave forward
    t = float(a.cmd("wavemini")["t"]); first = wt["list"].split()[0].split(":")[1].split("/")[1]
    a.cmd(f"waveset 0 {t + 3:.1f} {first}")
a.cmd("timecmd 3")  # endless (Troublesome valley): the first wave comes by itself after a few minutes
best = {"a": 0, "b": 0}
for k in range(180):
    time.sleep(2)
    ma, mb = a.cmd("wavemini"), b.cmd("wavemini")
    best["a"] = max(best["a"], ma["n"]); best["b"] = max(best["b"], mb["n"])
    if k % 15 == 0: print(k, "host", ma, "| guest", mb)
    if ma["n"] > 0 and mb["n"] > 0: break
print("max markers host/guest", best)
res["host shows the wave"] = best["a"] > 0
res["guest shows the wave"] = best["b"] > 0
print(res); print("PASS" if all(res.values()) else "FAIL")
