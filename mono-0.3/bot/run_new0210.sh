#!/bin/sh
# 0.2.9 playtest points, fixed in 0.2.10
cd /d/coop-test/src/dinao-coop/bot
r() { echo "== $*: $(timeout 900 python -u -W ignore "$@" 2>&1 | grep -E 'PASS|FAIL|CRASH|Error|^\{' | tail -2 | tr '\n' ' ' | cut -c1-700)"; }
r test_defeatclick.py; r test_hpbars.py; r test_trainwarn.py; r test_stacks.py; r test_towerout.py; r test_wavemap.py endless:-9
