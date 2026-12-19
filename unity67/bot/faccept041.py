"""Run the standard acceptance stages, then #133 on the same pair returning to the main menu."""
import runpy
from pathlib import Path
import fparity67 as parity

run = runpy.run_path(str(Path(__file__).with_name("accept67.py")))
if not run["joined"]:
    raise SystemExit(1)
try:
    result = parity.scenario(133, run["a"], run["b"])
except Exception as exc:
    print("[#133 menu input isolation] FAIL", repr(exc), flush=True)
    raise
print("[#133 menu input isolation] PASS", result, flush=True)
if run["fails"]:
    raise SystemExit(1)
