"""Load lock (orchestrator 2026-12-19 14:05): only one pair loads at a time, so the two pairs do not
fight for the D: hard disk. Directory D:/coop-test/dinao-u67/loadlock (mkdir is atomic); a lock older
than STALE seconds is taken over. The pair runner takes it before starting the copies; the bot frees it
when both copies are in the main menu and takes it again around each mission load."""
import os, shutil, time
LOCK = "D:/coop-test/dinao-u67/loadlock"
STALE = 720
_mine = False

def _tag():
    return f"pair {os.environ.get('DINAO_PAIR') or '1'} pid {os.getpid()}"

def acquire(why=""):
    global _mine
    t0 = time.time()
    while True:
        try:
            os.mkdir(LOCK)
            with open(f"{LOCK}/owner.txt", "w") as f: f.write(f"{_tag()} {why} {time.strftime('%H:%M:%S')}\n")
            _mine = True
            print(f"  load lock taken ({why}) after {time.time() - t0:.0f} s")
            return
        except FileExistsError:
            try: age = time.time() - os.path.getmtime(LOCK)
            except OSError: continue
            if age > STALE:
                print(f"  load lock stale ({age:.0f} s), taking it over")
                shutil.rmtree(LOCK, ignore_errors=True)
            else:
                time.sleep(3)

def release(why="", force=False):
    """free the lock if this pair holds it (force: the runner took it for us before the copies started)"""
    global _mine
    if not (_mine or force) or not os.path.isdir(LOCK): return
    try:
        own = open(f"{LOCK}/owner.txt").read()
    except OSError:
        own = ""
    if f"pair {os.environ.get('DINAO_PAIR') or '1'} " in own:
        shutil.rmtree(LOCK, ignore_errors=True)
        print(f"  load lock freed ({why})")
    _mine = False
