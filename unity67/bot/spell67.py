"""0.4.0 diagnosis: the spell circle (SpellTarget) of the SECOND side to choose Meteorite stays away (sbn6: guest after
its own spell stage, sbn7: host after the guest's circle). Chooses spells in turns on both sides and reports the game's
spell state (spellstate), the SpellTarget / SpellTargetProxy counts and what the partner copy looks like.
Usage: spell67.py <save>"""
import sys
import time

from pair67 import call, start

SAVE = sys.argv[1] if len(sys.argv) > 1 else "sandbox:0"
a, b, joined = start(SAVE)
print("[join]", "PASS" if joined else "FAIL")
if not joined:
    sys.exit(1)
time.sleep(8)
call(a, "res 5000"); call(a, "res 900 Souls")
cg = call(b, "buildinfo").get("camground")
cx, cz = (float(v.replace(",", ".")) for v in cg.split()) if cg else (0.0, 0.0)
print(f"centre {cx:.1f} {cz:.1f}")
print("obelisk:", call(a, f"spawn 99 {cx + 20} {cz}")); time.sleep(6)
N = {"host": a, "guest": b}
results = []


def state(tag):
    for who, d in N.items():
        print(f"  {tag} {who}: {call(d, 'spellstate')} SpellTarget {call(d, 'find SpellTarget 50').get('count')}"
              f" proxy {call(d, 'find SpellTargetProxy 50').get('count')} aim {call(d, 'aim')}", flush=True)


def choose(who, ty, tag):
    d = N[who]
    call(d, "ground off"); call(d, "vin on"); call(d, "vin mouse 220 160"); time.sleep(0.6)
    call(d, f"cmd SpellTypeChangeCommand param {ty} late"); time.sleep(3.5)
    n = call(d, "find SpellTarget 50").get("count", 0)
    print(f"[{tag}] {who} chooses {ty}: SpellTarget {n}", flush=True)
    results.append((tag, n > 0))
    state(tag)
    return n


def cancel(who, tag):
    d = N[who]
    call(d, "cmd SpellCancelCommand late"); time.sleep(3.5)
    print(f"  {tag} {who} cancel: SpellTarget {call(d, 'find SpellTarget 50').get('count')}")
    state(tag + " after cancel")
    call(d, "vin off"); time.sleep(1)


state("start")
choose("host", 1, "1 host first"); cancel("host", "1")
choose("host", 1, "2 host again"); cancel("host", "2")
choose("guest", 1, "3 guest after host"); cancel("guest", "3")
n = choose("host", 1, "4 host after guest")
if n == 0:
    cancel("host", "4")
    choose("host", 2, "5 host heal after guest"); cancel("host", "5")
    time.sleep(10)
    choose("host", 1, "6 host meteor after 10 s more")
cancel("host", "6")
choose("guest", 1, "7 guest again"); cancel("guest", "7")
# without vin: the plain cursor
call(a, "cmd SpellTypeChangeCommand param 1 late"); time.sleep(3.5)
print("[8 host without vin]", call(a, "find SpellTarget 50").get("count")); state("8")
call(a, "cmd SpellCancelCommand late"); time.sleep(2)
print("results:", " ".join(f"{t}={'ok' if ok else 'NO'}" for t, ok in results))

# part 2 (sbn6/lag2): the guest's meteor of the spell stage destroyed the obelisk, the circle stage spawned a new one,
# then the guest could not choose. Obelisk level on both sides through destroy and respawn.
ox, oz = cx + 20, cz


def obelisks(tag):
    for who, d in N.items():
        r = call(d, "find BuildingBase 3000 obj 99")
        print(f"  {tag} {who}: obelisks {r.get('count')} {r.get('ids', '')[:80]} state {call(d, 'spellstate')}", flush=True)


obelisks("before meteor")
for i in range(3):
    call(b, f"ground {ox:.2f} {oz:.2f}"); time.sleep(0.5)
    call(b, "cmd SpellTypeChangeCommand param 1 late"); time.sleep(1.2)
    call(b, "cmd SpellCastCommand late"); time.sleep(6)
    call(b, "cmd SpellCancelCommand late"); time.sleep(0.5)
    call(b, "ground off")
    obelisks(f"after guest meteor {i + 1}")
    if not call(a, "find BuildingBase 3000 obj 99").get("count"):
        break
print("new obelisk:", call(a, f"spawn 99 {ox} {oz}")); time.sleep(6)
obelisks("after respawn")
choose("guest", 1, "9 guest after respawn"); cancel("guest", "9")
choose("host", 1, "10 host after respawn"); cancel("host", "10")
time.sleep(20)
obelisks("20 s later")
choose("guest", 1, "11 guest 20 s later"); cancel("guest", "11")
print("results2:", " ".join(f"{t}={'ok' if ok else 'NO'}" for t, ok in results[-3:]))
