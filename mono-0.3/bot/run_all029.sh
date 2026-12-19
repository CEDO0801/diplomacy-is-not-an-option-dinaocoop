#!/bin/sh
cd /d/coop-test/src/dinao-coop/bot
r() { echo "== $*: $(timeout 900 python -u -W ignore "$@" 2>&1 | grep -E 'PASS|FAIL|CRASH|Error|^\{' | tail -2 | tr '\n' ' ' | cut -c1-700)"; }
r test_play028.py; r test_guestleave.py; r test_spellkeep.py 40
sh run_new028.sh; sh run_new026.sh; sh run_new025.sh; sh run_regression.sh; echo DONE
