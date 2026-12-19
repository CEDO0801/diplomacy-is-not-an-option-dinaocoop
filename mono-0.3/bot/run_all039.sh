#!/bin/sh
# 0.3.8 regression: core suite + tests touched by the 0.3.8 changes (selection handoff, boids, bars, research window)
cd /d/coop-test/src/dinao-coop/bot
for t in test_campflow038 test_handoff test_bars038 test_research_win test_join test_building_cmds test_construction test_train test_wall test_research test_multisel test_hpbars test_units_scale netlist_probe test_resume test_newgame test_rmark; do
  arg=""; [ "$t" = "test_newgame" ] && arg="-3"
  r=$(timeout 1500 python -u $t.py $arg 2>&1 | tail -40)
  echo "== $t: $(echo "$r" | grep -E '^(PASS|FAIL)' | tail -1)"
  echo "$r" | grep -E "^(PASS|FAIL)" >/dev/null || echo "$r" | tail -6
  echo "$r" | grep -E "^FAIL|check FAIL|FAILED" | head -4
done
powershell -NoProfile -ExecutionPolicy Bypass -File "D:\coop-test\dinao\stop-tests.ps1" >/dev/null 2>&1
echo "== done"
