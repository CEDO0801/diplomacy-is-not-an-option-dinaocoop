"""0.4.1 campaign session checks: both copies start in the main menu (run-fpair.ps1, empty -Save).
Rows: #96 guest cannot start a mission on the map, #31/#99 cutscene pause/speed only by the host, #101 end-of-campaign
choice window, #90 WaveDestroy trigger reaches the guest, #102 branch link on the guest (stage "branch"), #93 defeat
screen: guest click does not restart, #103 guest campaign progress after a won mission.
No Harmony patch is used: texts are read from the screen (sessnotice) and from the mod logs.
Arg 2: "<mission id or auto>[:stages]"; stages (comma list, default all but branch): map,cut,end,wave,branch,lose,win.
Test copies only (ports 47811/47812)."""
import re
import sys
import time

from drv import wait_port
from fsesslib67 import Mark, both_in_game, call, clock, dead, finish, menus, res, ss, st, until

ARG = sys.argv[2] if len(sys.argv) > 2 else "auto"
MISSION, _, STG = ARG.partition(":")
STAGES = set(x for x in STG.split(",") if x) or {"map", "cut", "end", "wave", "lose", "win"}

a = wait_port(47811, 300)
b = wait_port(47812, 300)
ok = menus(a, b)
res("0", "both in the main menu", bool(ok), f"A {st(a)} B {st(b)}")
if not ok:
    dead(("A", a), ("B", b))
    finish()
time.sleep(8)
cs = ss(b)
res("0", "guest connected", cs.get("connected") is True and cs.get("role") == "Guest", f"{cs.get('role')} {cs.get('connected')}")


def alive():
    if dead(("A", a), ("B", b)):
        finish("a copy died")


def playing(d):
    return call(d, "cutscene state").get("inPlay")


def cut(d):
    c = call(d, "cutscene state")
    s = call(d, "sesscut")
    return {"inPlay": c.get("inPlay"), "paused": c.get("paused"), "fast": s.get("fast"), "toggle": s.get("toggleOn"),
            "dir": s.get("dir"), "video": s.get("video"), "panel": s.get("panel"), "dirTime": s.get("dirTime"),
            "frame": s.get("frame"), "vtime": s.get("vtime"), "prepared": s.get("prepared")}


# ------------------------------------------------------------------ map: host opens the map, guest follows; #96
m = Mark()
print("host campmap open:", call(a, "campmap open 0"))
g1 = until(lambda: call(b, "campmap state").get("open") is True, 20, 1)
res("96", "guest follows the host onto the campaign map (setup)", g1 is True, " | ".join(m.since("B", r"campflow: guest follows")[:1]))
camp = call(a, "campaign").get("list", "").split("~")
withcut = [int(x.split()[0]) for x in camp if x.split() and x.split()[0].lstrip("-").isdigit() and "ONLYCUTSCENE" not in x and " cutscene " in x]
MISSION = MISSION.replace("id", "", 1) if MISSION.startswith("id") else MISSION  # "id-123": no leading minus for PowerShell
M = int(MISSION) if MISSION.lstrip("-").isdigit() else (withcut[0] if withcut else 0)
print("campaign:", " | ".join(camp[:14]))
print("mission", M, "start cutscene listed:", M in withcut)

if "map" in STAGES and g1:
    m = Mark()
    sn0 = call(b, "sessnotice Der Host wählt").get("hits", 0)
    r = call(b, f"mapstart {M}")
    time.sleep(1.5)
    sn = call(b, "sessnotice Der Host wählt")
    blk = m.wait("B", r"campflow: guest mission start blocked", 5)
    time.sleep(5)
    res("96", "guest mapstart blocked (mod log)", bool(blk), f"mapstart {r.get('ok')}")
    res("96", "guest map notice 'Der Host wählt und startet die Mission.' on screen", sn0 == 0 and (sn.get("hits") or 0) > 0,
        f"before {sn0}, after {sn.get('hits')} {sn.get('texts')}")
    res("96", "guest stays in its menu, no game load", st(b).get("scene") == "MainMenu" and not st(b).get("loading") and not playing(b), f"{st(b)}")
    res("96", "host untouched (still in its menu)", st(a).get("scene") == "MainMenu", f"{st(a).get('scene')}")
    res("96", "nothing sent to the host for it", not m.since("A", r"join|load"), " | ".join(m.since("A", r"join|load")[:2]))

# ------------------------------------------------------------------ host starts the mission; start cutscene: #31/#99
m = Mark()
print(f"host mapstart {M}:", call(a, f"mapstart {M}"))
hp = until(lambda: (st(a).get("scene") == "GameWorld" and playing(a)) or (call(a, "continue") and False), 240, 2)
gp = until(lambda: playing(b), 60, 1)
print("cutscene host", cut(a), "guest", cut(b))
if "cut" in STAGES:
    if not (hp and gp):
        res("99", "start cutscene on both", None if not hp else False,
            f"host {bool(hp)} guest {bool(gp)} (mission {M} without a start cutscene? pick one with 'cutscene' in the campaign list)")
    else:
        # 0.4.1: does the guest's cutscene actually run (director time / video frame advance)? fcamp8: guest director
        # 'Paused', video 'not playing' from the start while the host's played
        g0, h0 = cut(b), cut(a)
        time.sleep(3.0)
        g1, h1 = cut(b), cut(a)
        adv = lambda x, y: (y.get("dirTime") or 0) > (x.get("dirTime") or 0) or (y.get("frame") or 0) > (x.get("frame") or 0)
        print("cutscene run host", h0, "->", h1)
        print("cutscene run guest", g0, "->", g1)
        res("99", "guest's cutscene runs (director time or video frame advance in 3 s)", adv(g0, g1),
            f"guest dirTime {g0.get('dirTime')} -> {g1.get('dirTime')}, frame {g0.get('frame')} -> {g1.get('frame')}, "
            f"prepared {g1.get('prepared')} | host dirTime {h0.get('dirTime')} -> {h1.get('dirTime')}, frame {h0.get('frame')} -> {h1.get('frame')}")
        sa_, sb_ = call(a, "sesscut"), call(b, "sesscut")
        print("cutscene asset host", {k: sa_.get(k) for k in ("asset", "dur", "dataTarget", "dirTime")},
              "guest", {k: sb_.get(k) for k in ("asset", "dur", "dataTarget", "dirTime")})
        res("99", "guest plays the same cutscene as the host (timeline asset)", bool(sa_.get("asset")) and sa_.get("asset") == sb_.get("asset"),
            f"host {sa_.get('asset')} guest {sb_.get('asset')}")
        if not adv(g0, g1) and "dplay" in STAGES:
            # experiment: does the guest's director run when told to play?
            print("guest dplay:", call(b, "sesscut dplay"))
            g2 = cut(b); time.sleep(2.0); g3 = cut(b)
            res("99", "experiment: guest director runs after Play()", None,
                f"dirTime {g2.get('dirTime')} -> {g3.get('dirTime')}, dir {g3.get('dir')}, video {g3.get('video')}")
        # guest presses pause (the cutscene's pause key / TogglePause). z15h (owner 2026-12-18): the guest may pause,
        # the host carries it out and both follow
        mg = Mark()
        call(b, "cutscene pause")
        gp = until(lambda: cut(b).get("paused") is True and cut(a).get("paused") is True, 6, 0.5)
        res("99", "guest pause pauses both (host and guest)", bool(gp), f"host {cut(a)} guest {cut(b)}")
        res("99", "guest pause wish applied on the host (log)", bool(m.wait("A", r"cutskip: guest pause wish applied on the host: pause", 4)))
        time.sleep(1.0)
        res("99", "both stay paused (guest does not snap back)", cut(a).get("paused") is True and cut(b).get("paused") is True,
            f"host {cut(a)} guest {cut(b)}")
        call(b, "cutscene pause")
        gq = until(lambda: cut(b).get("paused") is False and cut(a).get("paused") is False, 6, 0.5)
        res("99", "guest play resumes both", bool(gq), f"host {cut(a)} guest {cut(b)}")
        nt = call(b, "sessnotice Nur der Host kann pausieren")
        res("99", "no notice 'Nur der Host kann pausieren' any more", not (nt.get("hits") or 0), f"overlay {nt.get('overlay')} tmp {nt.get('tmp')}")
        time.sleep(3.5)  # notice limit: once per 3 s
        f0 = cut(b)
        print("guest speed click:", call(b, "sesscut speed"))
        time.sleep(1.5)
        f1 = cut(b)
        nt = call(b, "sessnotice das Tempo ändern")
        bl = m.wait("B", r"cutskip: guest das Tempo ändern blocked", 4)
        res("31", "guest speed click blocked (log)", bool(bl), f"toggle usable on the guest: {f0.get('toggle')}")
        res("31", "guest speed click changes nothing (both stay x1)", f1.get("fast") == f0.get("fast") and cut(a).get("fast") == f0.get("fast"),
            f"guest {f0.get('fast')} -> {f1.get('fast')}, host {cut(a).get('fast')}")
        res("31", "notice 'Nur der Host kann das Tempo ändern' shown on the guest", (nt.get("hits") or 0) > 0, f"overlay {nt.get('overlay')} tmp {nt.get('tmp')}")
        # the host's pause and speed reach the guest
        mh = Mark()
        call(a, "cutscene pause")
        gpz = until(lambda: cut(b).get("paused") is True, 6, 0.5)
        res("99", "host pause pauses the guest's cutscene", cut(a).get("paused") is True and bool(gpz),
            f"host {cut(a)} guest {cut(b)} | " + " | ".join(mh.since("B", r"guest follows the host: pause")[:1]))
        call(a, "cutscene pause")
        gpl = until(lambda: cut(b).get("paused") is False, 6, 0.5)
        res("99", "host play resumes the guest", cut(a).get("paused") is False and bool(gpl), f"guest {cut(b)}")
        call(a, "sesscut speed")
        gsp = until(lambda: cut(b).get("fast") is True, 6, 0.5)
        res("31", "host speed x1.5 reaches the guest", cut(a).get("fast") is True and bool(gsp), f"host {cut(a)} guest {cut(b)}")
        call(a, "sesscut speed")
        gsb = until(lambda: cut(b).get("fast") is False, 6, 0.5)
        res("31", "host speed back to x1 reaches the guest", cut(a).get("fast") is False and bool(gsb), f"guest {cut(b)}")
        time.sleep(3.5)  # notice limit
        call(b, "cutscene skip")
        time.sleep(2.0)
        res("99", "guest skip blocked: both still in the cutscene", playing(a) is True and playing(b) is True
            and bool(m.wait("B", r"cutskip: guest skip blocked", 4)), f"host {playing(a)} guest {playing(b)}")
        call(a, "cutscene skip")
        ea = until(lambda: playing(a) is False, 20, 1)
        eb = until(lambda: playing(b) is False, 20, 1)
        res("99", "host skip ends the cutscene on both", bool(ea) and bool(eb), f"host {playing(a)} guest {playing(b)}")
ig = both_in_game(a, b, 300)
if not ig and st(a).get("scene") == "GameWorld" and st(b).get("scene") == "GameWorld":
    # 0.4.1: some missions (undead 5c) open paused (start panel); give the game time to resume before failing
    print("both in GameWorld but paused; waiting for timeScale > 0", flush=True)
    def unpause():  # like mission67.py: continue, skip a start cutscene, start the clock (timecmd 3)
        call(a, "continue")
        if cut(a).get("inPlay"):
            call(a, "cutscene skip")
        if (call(a, "sessiontime").get("t") or 0) < 1:
            call(a, "timecmd 3")
        call(b, "continue")
        return (st(a).get("timeScale") or 0) > 0 and (st(b).get("timeScale") or 0) > 0
    ig = until(unpause, 90, 3) and both_in_game(a, b, 30)
res("0", "both in the mission", ig, f"A {st(a)} B {st(b)} mission {call(a, 'missionid').get('id')}/{call(b, 'missionid').get('id')}")
if not ig:
    alive()
    finish("not in the game, later stages skipped")
time.sleep(5)

# ------------------------------------------------------------------ #74 self-producer pause symbol (0.4.1, Review ANALYSE-74 fallback: undead mission)
if "sp" in STAGES:
    sp = call(a, "find SelfProducer 40 not CurrentBuildingForConstruction").get("ids", "").split()
    print("self-producers host", sp[:6], "bldsp", str(call(a, "bldsp SelfProducer 20000"))[:300], flush=True)
    if not sp:
        res("74", "self-producer for the pause symbol", None, "no SelfProducer in this mission either")
    else:
        e = sp[0]
        ge = (call(b, f"uwire in {e}").get("ids") or ["null"])[0]
        def ind(d):
            return {(x[0], x[1]) for x in call(d, "bldind").get("s", [])}
        h0, g0 = ind(a), ind(b)
        call(a, f"tag {e} + Selected"); time.sleep(0.6)
        call(a, "cmd SelfProducerPauseCommand param 1 late"); time.sleep(3)
        call(a, f"tag {e} - Selected")
        hp, gp = call(a, f"bldindof {e}"), call(b, f"bldindof {ge}")
        print("  paused host", str(hp)[:400], "guest", ge, str(gp)[:400], flush=True)
        ok = False
        for _ in range(6):
            h1, g1 = ind(a), ind(b)
            ok = h1 == g1 and len(h1) > len(h0)
            if ok:
                break
            time.sleep(2)
        res("74", "pause symbol on host and guest", ok and "Paused" in str(hp) and "Paused" in str(gp),
            f"symbols host {len(h0)}->{len(h1)} guest {len(g0)}->{len(g1)}; host has Paused {'Paused' in str(hp)}, guest {'Paused' in str(gp)}")
        call(a, f"tag {e} + Selected"); time.sleep(0.6)
        call(a, "cmd SelfProducerPauseCommand param 0 late"); time.sleep(3)
        call(a, f"tag {e} - Selected")
        hq, gq = call(a, f"bldindof {e}"), call(b, f"bldindof {ge}")
        res("74", "resume clears the symbol on both (mutation)", "Paused" not in str(hq) and "Paused" not in str(gq), f"host {str(hq)[:200]} guest {str(gq)[:200]}")
    alive()

# ------------------------------------------------------------------ #101 end-of-campaign choice window
if "end" in STAGES:
    ea0, eb0 = call(a, "sessend state"), call(b, "sessend state")
    print("end window host", ea0, "guest", eb0)
    if not (ea0.get("scene") and eb0.get("scene")):
        # Review ANALYSE-101: the real trigger is Mission10Update once no InnerMissionEventObject+Enemy (king guards) is alive.
        # The host kills the guards like a won fight; the window opens after a delay on both sides (guest via its own mission).
        def guards(d):
            g = set(call(d, "find InnerMissionEventObject 400").get("ids", "").split())
            return sorted(g & set(call(d, "find Enemy 4000").get("ids", "").split()))
        kg = guards(a)
        print(f"king guards host {len(kg)} guest {len(guards(b))}", flush=True)
        for e in kg:
            call(a, f"set {e} Health currentHealth 0")
        t0 = time.time()
        while time.time() - t0 < 150:
            ea0, eb0 = call(a, "sessend state"), call(b, "sessend state")
            if ea0.get("scene") and ea0.get("active") and eb0.get("scene") and eb0.get("active"):
                break
            if not guards(a) and time.time() - t0 > 20 and int(time.time() - t0) % 30 < 3:
                print(f"  {time.time() - t0:.0f} s: guards host 0 guest {len(guards(b))}; host {ea0} guest {eb0}", flush=True)
            time.sleep(3)
        print(f"after guards {time.time() - t0:.0f} s: host {ea0} guest {eb0}", flush=True)
        res("101", "real trigger opens the window on both", bool(ea0.get("scene") and ea0.get("active") and eb0.get("scene") and eb0.get("active")),
            f"guards {len(kg)}; host scene {ea0.get('scene')} active {ea0.get('active')}; guest scene {eb0.get('scene')} active {eb0.get('active')}")
    if not (ea0.get("ok") and ea0.get("scene") and eb0.get("ok") and eb0.get("scene")):
        res("101", "EndCampaignChoiceWindow in this scene", None,
            "not in this mission's scene: it exists in the last campaign mission (needs a save in mission 10; none among the test saves)")
        print("saves A:", call(a, "saves").get("saves"))
    else:
        m = Mark()
        call(b, "sessend show")  # the guest's own window opens first: buttons must be off
        time.sleep(1.5)
        gs = call(b, "sessend state")
        call(b, "sessend click L")
        time.sleep(1.0)
        g2 = call(b, "sessend state")
        res("101", "guest window buttons off", gs.get("leftInteract") is False and gs.get("rightInteract") is False,
            f"{gs} | " + " | ".join(m.since("B", r"choice: end choice shown")[:1]))
        res("101", "guest click runs nothing", g2.get("leftRan") == gs.get("leftRan"), f"{gs.get('leftRan')} -> {g2.get('leftRan')}")
        h0 = call(a, "sessend show")
        time.sleep(1.5)
        call(a, "sessend click L")
        time.sleep(1.0)
        h1 = call(a, "sessend state")
        snt = m.wait("A", r"choice: sent endL", 5)
        ran = m.wait("B", r"choice: guest ran the host's end choice endL", 10)
        g3 = call(b, "sessend state")
        res("101", "host click runs the host's choice", (h1.get("leftRan") or 0) == (h0.get("leftRan") or 0) + 1, f"{h0.get('leftRan')} -> {h1.get('leftRan')}")
        res("101", "host choice sent", bool(snt))
        res("101", "guest runs the host's choice", bool(ran) and (g3.get("leftRan") or 0) == (g2.get("leftRan") or 0) + 1,
            f"guest leftRan {g2.get('leftRan')} -> {g3.get('leftRan')}")
        call(a, "sessend hide")
        call(b, "sessend hide")
    alive()

# ------------------------------------------------------------------ #90 WaveDestroy trigger reaches the guest
if "wave" in STAGES:
    ta, tb = call(a, "sesstrig"), call(b, "sesstrig")
    print("triggers host", ta.get("n"), ta.get("list"), "guest", tb.get("n"), tb.get("list"))
    if not ta.get("ok") or not ta.get("n"):
        res("90", "WaveDestroy trigger in this mission", None, f"host has none ({ta}); run with the mission that has one (1a = id 2)")
    else:
        res("90", "guest has the same WaveDestroy triggers", sorted(k.split("=")[0] for k in ta.get("list", [])) == sorted(k.split("=")[0] for k in tb.get("list", [])),
            f"host {ta.get('n')} guest {tb.get('n')}")
        wt = call(a, "wavetable")
        print("wavetable:", wt)
        waves = [x for x in str(wt.get("list", "")).split() if ":" in x]

        # 0.4.1 fcamp8: _triggerCounts counts DOWN on a pull (host and guest 5 -> 4); a pull is any change of the sum
        def kill_round(label, expect_guest):
            m = Mark()
            sa0, sb0 = call(a, "sesstrig").get("sum", 0), call(b, "sesstrig").get("sum", 0)
            # bring the first wave forward (spawns now), wait for its enemies, then they all fall
            # 0.4.1 fcamp6: the map's own enemies (419) were killed before the wave spawned; wait for wave units
            # (more enemies than before), kill them all, then give the game time to end the wave
            e0 = call(a, "sesstrig").get("enemies") or 0
            if waves:
                cnt = waves[0].split("/")[-1]
                call(a, f"waveset 0 0 {cnt if cnt.isdigit() and int(cnt) > 0 else 1}")
            en = until(lambda: (call(a, "sesstrig").get("enemies") or 0) > e0, 90, 2)
            print(label, "enemies before", e0, "after the wave start", call(a, "sesstrig").get("enemies"), "wavetable", call(a, "wavetable").get("list"), flush=True)
            time.sleep(3)
            k = call(a, "sesstrig kill")
            print(label, "enemies", en, "kill:", k.get("killed"))
            up = until(lambda: (call(a, "sesstrig").get("sum") or 0) != sa0 or (call(a, "sesstrig kill") and False), 60, 3)
            gu = until(lambda: (call(b, "sesstrig").get("sum") or 0) != sb0, 15, 1) if up else None
            sa1, sb1 = call(a, "sesstrig").get("sum", 0), call(b, "sesstrig").get("sum", 0)
            return m, up, gu, (sa0, sa1, sb0, sb1), en, k

        m, up, gu, sums, en, k = kill_round("round 1:", True)
        res("90", "host: the wave falls and pulls its WaveDestroy trigger (setup)", True if up else None, f"sums {sums}, enemies {en}, killed {k.get('killed')}")
        def pull_round(i):
            # fallback setup: the host's EventTriggersSystem pulls the trigger directly (same PullTrigger call the
            # wave end makes); measures the sync path, not the game's wave end
            m = Mark()
            sa0, sb0 = call(a, "sesstrig").get("sum", 0), call(b, "sesstrig").get("sum", 0)
            pr = call(a, f"sesstrig pull {i}")
            up = until(lambda: (call(a, "sesstrig").get("sum") or 0) != sa0, 10, 1)
            gu = until(lambda: (call(b, "sesstrig").get("sum") or 0) != sb0, 15, 1) if up else None
            sums = (sa0, call(a, "sesstrig").get("sum", 0), sb0, call(b, "sesstrig").get("sum", 0))
            return m, up, gu, sums, pr

        direct = not up
        if direct:
            m, up, gu, sums, pr = pull_round(0)
            res("90", "host pulls its WaveDestroy trigger directly (fallback setup)", bool(up), f"{pr.get('pulled')} {pr.get('error', '')} sums {sums}")
        if up:
            sent = m.since("A", r"wave trigger sent:")
            got = m.since("B", r"wave trigger from the host (pulled|not registered)")
            res("90", "host sends the trigger", bool(sent), " | ".join(sent[:1]))
            res("90", "guest pulls the same trigger", bool(gu) and any("pulled" in x for x in got), f"guest sum {sums[2]} -> {sums[3]} | " + " | ".join(got[:1]))
            res("90", "guest count equals the host's", sums[3] - sums[2] == sums[1] - sums[0], f"{sums}")
            # mutation: wavetrig off on the host, the next wave's trigger must not reach the guest
            if direct:
                call(a, "feature wavetrig off")
                m, up, gu, sums, pr = pull_round(1 if (ta.get("n") or 0) > 1 else 0)
                call(a, "feature wavetrig on")
                res("90", "mutation: with wavetrig off the guest count stays", bool(up) and not gu and sums[3] == sums[2], f"{sums}")
            elif len(waves) > 1:
                waves = waves[1:]
                call(a, "feature wavetrig off")
                m, up, gu, sums, en, k = kill_round("round 2 (wavetrig off):", False)
                call(a, "feature wavetrig on")
                if up:
                    res("90", "mutation: with wavetrig off the guest count stays", not gu and sums[3] == sums[2], f"{sums}")
                else:
                    res("90", "mutation round", None, f"host trigger did not fire again ({sums}): WaveDestroy may be once per mission")
    alive()

# ------------------------------------------------------------------ #102 branch link on the guest (optional)
if "branch" in STAGES:
    want = next((x.split("=")[1] for x in STG.split(",") if x.startswith("branch=")), "")
    # #28 (0.4.1): the guest's own branch panel: a left click is blocked and shows "Der Host entscheidet" (fui1-4 had no
    # cutscene object on the guest; here the guest played the start cutscene first)
    gsh = call(b, "branchpanel show")
    if not gsh.get("ok"):
        res("28", "'Der Host entscheidet' (branch panel)", None, f"panel not shown on the guest: {gsh.get('error')}")
    else:
        time.sleep(1.0)
        n0, h0 = call(b, "sessnotice Der Host entscheidet").get("hits", 0), call(a, "sessnotice Der Host entscheidet").get("hits", 0)
        mg = Mark()
        call(b, "branchpanel left")
        gn = until(lambda: (call(b, "sessnotice Der Host entscheidet").get("hits") or 0) > n0, 4, 0.3)
        glg = mg.wait("B", r"choice: guest clicked .*blocked", 3)
        gst = call(b, "branchpanel state")
        hn = call(a, "sessnotice Der Host entscheidet").get("hits", 0)
        res("28", "'Der Host entscheidet' on the guest (branch panel click)", bool(gn) and bool(glg) and hn == h0,
            f"guest notice {bool(gn)} {call(b, 'sessnotice Der Host entscheidet').get('texts')}, log {bool(glg)}, host hits {h0}->{hn}, panel {gst}")
        res("28", "guest click sends nothing to the host", not mg.since("A", r"choice: (guest|applied|got)"), " | ".join(mg.since("A", r"choice:")[:2]))
        call(b, "branchpanel close")
        time.sleep(1.0)
    pa0, pb0 = call(a, "sessprofile"), call(b, "sessprofile")
    m = Mark()
    sh = call(a, f"branchpanel show {want}".strip())
    time.sleep(2)
    print("host branch panel:", sh, "->", call(a, "branchpanel other"))
    sent = m.wait("A", r"choice: sent other \(mission .*link ", 10)
    L = None
    if sent:
        mm = re.search(r"link (-?\d+)", sent[0])
        L = int(mm.group(1)) if mm else None
    res("102", "host sends the other-branch choice with its link", L is not None, " | ".join(sent[:1]))
    if L is not None:
        add = m.wait("B", rf"choice: guest profile: link {L} added", 20)
        pb1 = call(b, f"sessprofile {L}")
        before = str(L) in pb0.get("links", "").split()
        res("102", "guest profile gets the link (log)", bool(add))
        res("102", "guest profile holds the link", pb1.get("has") is True and (not before), f"before {before}, after {pb1.get('links')}")
        res("102", "same links on host and guest", call(a, "sessprofile").get("links") == pb1.get("links"),
            f"host {call(a, 'sessprofile').get('links')} guest {pb1.get('links')}")
    nb = both_in_game(a, b, 300)
    res("102", "both follow into the other branch's game", nb, f"mission {call(a, 'missionid').get('id')}/{call(b, 'missionid').get('id')}")
    if not nb:
        alive()
        finish()

# ------------------------------------------------------------------ #93 defeat screen: guest click does not restart
if "lose" in STAGES:
    def wl(d):
        return call(d, "winlose")

    call(a, "timecmd 3")
    time.sleep(2)
    n0 = ss(b).get("norestartBlocked", 0)
    m = Mark()
    print("endmission lose:", call(a, "endmission lose"))
    ho = until(lambda: wl(a).get("open"), 30, 1)
    go = until(lambda: wl(b).get("open"), 30, 1)
    res("93", "defeat screen on host and guest (setup)", bool(ho) and bool(go), f"host {wl(a)} guest {wl(b)}")
    if ho and go:
        time.sleep(4)
        gc = call(b, "screenclick")
        print("guest left click:", gc)
        time.sleep(5)
        n1 = ss(b).get("norestartBlocked", 0)
        res("93", "guest click hits the defeat screen's button", gc.get("via", "none") != "none", f"via {gc.get('via')} hits {gc.get('hits')}")
        res("93", "guest restart blocked (counter and log)", n1 == n0 + 1 and bool(m.since("B", r"restart click on the defeat screen ignored")), f"{n0} -> {n1}")
        res("93", "guest stays on its defeat screen in the same game", st(b).get("scene") == "GameWorld" and wl(b).get("open") is True
            and not m.since("B", r"join: (asked|loading)"), f"{st(b).get('scene')} {wl(b)}")
        res("93", "host untouched by the guest click", wl(a).get("open") is True and st(a).get("scene") == "GameWorld", f"{wl(a)}")
        mh = Mark()
        hc = call(a, "screenclick")
        print("host left click:", hc)
        fol = mh.wait("B", r"host is loading another save|join: loading the host's save|host loads", 120)
        res("93", "host click restarts, the guest follows", hc.get("via", "none") != "none" and bool(fol), f"via {hc.get('via')} | " + " | ".join(fol[:1]))
        rg = both_in_game(a, b, 300)
        res("93", "both in the restarted mission", rg, f"A {st(a)} B {st(b)}")
        if not rg:
            alive()
            finish()
    alive()

# ------------------------------------------------------------------ #103 guest campaign progress after a won mission
if "win" in STAGES:
    MID = call(a, "missionid").get("id")
    pa0, pb0 = call(a, "sessprofile"), call(b, "sessprofile")
    print("profiles before: host", pa0, "guest", pb0)
    call(a, "timecmd 3")
    time.sleep(2)
    m = Mark()
    print("endmission win:", call(a, "endmission win"))
    until(lambda: call(a, "winlose").get("open") and call(b, "winlose").get("open"), 30, 1)
    time.sleep(4)
    hc = call(a, "screenclick")
    print("host left click:", hc)
    # missions with an outro: the click starts it; the host skips it like a player, then clicks again if needed
    end = time.time() + 120
    while time.time() < end:
        if playing(a):
            call(a, "cutscene skip")
        if st(a).get("scene") == "MainMenu" or (not call(a, "winlose").get("open") and not playing(a)):
            break
        time.sleep(3)
    if call(a, "winlose").get("open"):
        print("host second click:", call(a, "screenclick"))
    time.sleep(10)
    pa1 = call(a, "sessprofile")
    # 0.4.1 fcamp6/7: in 6.7 the campaign keeps its progress in completedLinks (completedMissionIds stays empty on
    # the host too); a won mission adds its link. The guest must gain the same new links as the host.
    L = lambda p: set((p.get("links") or "").split())
    hnew = L(pa1) - L(pa0)
    pb1 = until(lambda: (lambda p: p if hnew and hnew <= L(p) else None)(call(b, "sessprofile")), 60, 3) or call(b, "sessprofile")
    print("profiles after: host", pa1, "guest", pb1)
    was = bool(hnew) and hnew <= L(pb0)
    res("103", "host has the mission as done (setup)", bool(hnew), f"mission {MID}: host links {pa0.get('links')} -> {pa1.get('links')} (missions '{pa1.get('missions')}')")
    res("103", "guest has the mission as done", (hnew <= L(pb1)) if not was else None,
        f"mission {MID}: guest links {pb0.get('links')} -> {pb1.get('links')}, host new {sorted(hnew)}" + (" (already done before: use a fresh profile)" if was else ""))
    res("103", "guest follows the host off the win screen", bool(m.since("B", r"follows the host off the win screen|host is loading|join: loading")),
        " | ".join(m.since("B", r"campflow: .*win")[:2]))
    alive()

print("A", ss(a).get("scene"), "B", ss(b).get("scene"))
alive()
finish()
