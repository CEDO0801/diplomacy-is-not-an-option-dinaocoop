"""DINAO 0.4.7. Pair 1 TCP, test copies only. Use 'boot' for one host startup
or run-fpair-rel.ps1 with the City of Joy mission start for the two-copy test.
The mutation disables pupheal on the guest while the game destroys a puppet.
"""
import math
import sys
import time

import loadlock
from drv import wait_port
from fsesslib67 import Mark, both_in_game, call, finish, menus, res, st, until


def peek(driver, role):
    first = call(driver, "steamsim peek")
    time.sleep(0.7)
    last = call(driver, "steamsim peek")
    res("S", role + " sees real dispatcher calls", last.get("installed") is True
        and last.get("role") == role and last.get("calls", 0) > first.get("calls", 0)
        and last.get("callbacks", 0) > 0, f"{first} -> {last}")


def pos(driver, entity):
    if entity and entity != "null":
        p = call(driver, "pos " + entity)
        if p.get("ok"):
            return p["x"], p["z"]


def wire(direction, entity):
    return (call(b, f"uwire {direction} {entity}").get("ids") or ["null"])[0]


def hp(driver, entity):
    return call(driver, f"get {entity} Health currentHealth").get("value")


def census(driver):
    rows = (x.split() for x in call(driver, "census").get("list", "").split(";") if x)
    return {row[5]: row for row in rows}


def stats():
    return call(b, "ecspups 0")


def recovered(host, old):
    new = wire("in", host)
    if new not in ("null", old) and pos(b, new):
        return new


def matches(host, new):
    p, q = pos(a, host), pos(b, new)
    return bool(p and q and math.dist(p, q) < 0.02)


def check_return(host, old):
    new = until(lambda: recovered(host, old), 8, 0.2)
    res("R", "new entity for the same host key", bool(new), f"{host}: {old} -> {new}")
    if not new:
        return
    # Freeze both clocks for simultaneous position checks. The host can move a
    # soldier between two driver calls, and the guest interpolates a few frames behind.
    running = st(a).get("timeScale", 0) > 0
    if running:
        call(a, "timecmd 2")
    paused = until(lambda: st(a).get("timeScale") == st(b).get("timeScale") == 0, 5, 0.15)
    res("R", "clocks paused for position comparison", bool(paused))
    time.sleep(0.35)
    comps = call(b, "comps " + new).get("comps", "").split()
    res("R", "enabled model transform and reverse command mapping",
        "LocalToWorld" in comps and "Disabled" not in comps and "InternalDisable" not in comps
        and wire("out", new) == host, f"{host}: {new} {comps[:10]}")
    life = hp(a, host)
    kind = census(a).get(host, [])[:2]
    res("R", "host position, object type and health restored", matches(host, new)
        and life is not None and life == hp(b, new)
        and bool(kind) and kind == census(b).get(new, [])[:2],
        f"obj {kind} host {pos(a, host)} hp {life}, guest {pos(b, new)} hp {hp(b, new)}")
    x, z = pos(a, host)
    moved = call(a, f"teleport {host} {x + 2.5:.3f} {z:.3f}")
    res("R", "later host movement reaches the same replacement", moved.get("ok") is True
        and bool(until(lambda: matches(host, new), 5, 0.15)) and wire("in", host) == new,
        f"host {pos(a, host)} guest {pos(b, new)}")
    if running:
        call(a, "timecmd 3")
        until(lambda: st(b).get("timeScale", 0) > 0, 5, 0.15)


a = wait_port(47811, 120)
if sys.argv[1] == "boot":
    peek(a, "Host")
    finish()

b = wait_port(47812, 180)
if not menus(a, b):
    res("0", "both menus", False, f"{st(a)} {st(b)}")
    finish()
time.sleep(4)
print("load", call(a, "load " + sys.argv[1]), flush=True)
joined = both_in_game(a, b)
loadlock.release("both in game", force=True)
if not res("0", "both in game", joined, f"{st(a)} {st(b)}"):
    finish()
time.sleep(4)
call(a, "timecmd 3")
for d, role in ((a, "Host"), (b, "Guest")):
    peek(d, role)
    fake = call(d, "steamjoin fake 424242")
    res("S", role + " fake 337 dry run", fake.get("ran") == 1 and fake.get("last") == "424242"
        and "424242" in fake.get("connect", ""), str(fake))

pairs = []
# The default enemy query also returns stationary structures. Start with
# cleanup-bearing movers from the guest map, like fcrash67's remnant probe.
units = census(a)
cleanup = call(b, "ecscleanup 4000").get("examples", [])
print("census", len(units), "cleanup", len(cleanup), flush=True)
for item in cleanup:
    h, g = item["host"], item["e"]
    row = units.get(h)
    if not row or row[0] != "enemy" or float(row[6]) <= 1:
        continue
    comps = call(b, "comps " + g).get("comps", "").split()
    if "BuildingCacheState" in comps or "UnitCacheState" not in comps:
        continue
    if pos(b, g) and wire("in", h) == g and hp(a, h):
        print("candidate", row, g, flush=True)
        pairs.append((h, g))
    if len(pairs) == 3:
        break
if not res("0", "three mapped units with health", len(pairs) == 3, str(pairs)):
    finish()
mark = Mark()
baseline = stats()
h, g = pairs[0]
injury = call(a, f"set {h} Health currentHealth {float(hp(a, h)) * 0.6:.3f}")
res("M", "non-default health before loss", injury.get("ok") is True
    and bool(until(lambda: hp(b, g) == injury.get("value"), 3, 0.15)), str(injury))
sw = call(b, "feature pupheal off")
tag = call(b, f"tag {g} + Components.RawComponents.DelayedDestroy")
gone = until(lambda: not pos(b, g), 6, 0.1)
time.sleep(3)
mut = stats()
res("M", "DelayedDestroySystem removes only guest copy", tag.get("has") is True and bool(gone)
    and bool(pos(a, h)) and not call(b, "comps " + g).get("ok"), f"{tag} {mut}")
res("M", "mutation caught: no replacement with pupheal off", "pupheal" in sw.get("off", "")
    and mut.get("gone", 0) > baseline.get("gone", 0) and not recovered(h, g), str(mut))
call(b, "feature pupheal on")
check_return(h, g)

# Same game system again with the fix enabled from the start.
g = wire("in", h)
if pos(b, g):
    second = call(b, f"tag {g} + Components.RawComponents.DelayedDestroy")
    res("R", "repeat the delayed destruction with healing already enabled", second.get("has") is True)
    check_return(h, g)

h, g = pairs[1]
call(a, "timecmd 2")
paused = until(lambda: st(b).get("timeScale") == 0, 5, 0.2)
r = call(b, f"ecsdestroy {h} apply")
res("G", "guard survives same-frame write to cleanup remnant while paused",
    bool(paused) and r.get("applied") is True and "CleanupEntity" in r.get("left", ""), r.get("left"))
check_return(h, g)
call(a, "timecmd 3")
time.sleep(2)

h, g = pairs[2]
call(b, "feature pupheal off")
lost = call(b, "ecsdestroy " + h)
removed = call(a, f"tag {h} + Components.RawComponents.DelayedDestroy")
until(lambda: not pos(a, h) and not stats().get("gone"), 6, 0.25)
call(b, "feature pupheal on")
time.sleep(3)
after = stats()
res("D", "host removal wins, no resurrection", lost.get("ok") is True and removed.get("has") is True
    and not pos(a, h) and not recovered(h, g) and after.get("restored", 0) == baseline.get("restored", 0) + 3, str(after))
res("D", "no stale map, reverse or prediction entries", after.get("gone") == 0 and after.get("noTransform") == 0
    and after.get("mapped") == after.get("tracked") == after.get("reverse"), str(after))
for who in ("A", "B"):
    errors = mark.since(who, "SEHException|EcsMissingException|ERROR in |snapshot apply failed|puppet write skipped|NullReference")
    res("E", who + " no apply errors", not errors, str(errors[:3]))
res("E", "both still running", all(call(d, "ping").get("ok") is True for d in (a, b)))
finish()
