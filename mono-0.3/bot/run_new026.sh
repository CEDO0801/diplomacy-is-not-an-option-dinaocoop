#!/bin/sh
cd /d/coop-test/src/dinao-coop/bot
for t in test_play026 test_farm_owner; do echo "== $t: $(timeout 620 python -u -W ignore $t.py 2>&1 | tail -2 | tr '\n' ' ')"; done
echo "== test_guard: $(timeout 150 python -W ignore test_guard.py 2>&1 | tail -1)"
