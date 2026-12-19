#!/bin/sh
# runs the main bot tests one after another; prints the last result line of each
cd /d/coop-test/src/dinao-coop/bot
for t in test_join test_building_cmds test_construction test_train test_market test_guest_panel test_wall test_wall_destroy test_alerts test_graves test_research test_formation test_resume test_newgame; do
  arg=""; [ "$t" = "test_newgame" ] && arg="-3"
  r=$(timeout 1500 python -u $t.py $arg 2>&1 | tail -40)
  echo "== $t: $(echo "$r" | grep -E '^(PASS|FAIL)' | tail -1)"
  echo "$r" | grep -E "^(PASS|FAIL)" >/dev/null || echo "$r" | tail -4
done
