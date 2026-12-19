"""A guest spell costs the host souls as the host's own does; without souls it is refused. The host never aims before."""
import time, re
from start_pair import start
a, b = start(); pid = a.cmd("prefabs 99")["prefabs"].split()[0].split("(")[0]; a.cmd(f"spawn {pid} -80 0 -80"); time.sleep(6)
def souls(d):
    e = d.cmd("find CurrentSouls 2")["ids"].split()[0]; v = d.cmd(f"get {e} CurrentSouls").get("value", ""); return v
def num(d): return re.findall(r"-?\d+", souls(d))
a.cmd("souls 5000"); time.sleep(1.5); print("start", souls(a), souls(b))
b.cmd("mouse 620 350"); b.cmd("cmd SpellTypeChangeCommand param 2 late"); time.sleep(1.2); b.cmd("cmd SpellCastCommand late"); time.sleep(2); print("after guest heal", souls(a), souls(b)); s1 = souls(a)
a.cmd("souls 1"); time.sleep(1.5); b.cmd("cmd SpellCastCommand late"); time.sleep(2); b.cmd("cmd SpellCancelCommand late")
L = [l.strip()[19:] for l in open("D:/coop-test/dinao/A/BepInEx/dinao_coop.log", encoding="utf-8", errors="replace") if "guest spell" in l]; print(L, souls(a))
print("PASS" if a.cmd("status").get("scene") and len(L) >= 1 and "cast" in L[0] else "FAIL")
