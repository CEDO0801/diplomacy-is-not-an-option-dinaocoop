#!/bin/sh
cd /d/coop-test/src/dinao-coop/bot
r() { echo "== $*: $(timeout 900 python -u -W ignore "$@" 2>&1 | grep -E 'PASS|FAIL|CRASH|Error|^\{' | tail -2 | tr '\n' ' ' | cut -c1-700)"; }
r test_play027.py; r test_hostwall.py; r test_th.py
r test_farm_destroy.py host; r test_farm_destroy.py guest; r test_farm_destroy.py host built; r test_farm_mid.py
