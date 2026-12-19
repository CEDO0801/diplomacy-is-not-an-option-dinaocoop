#!/bin/sh
cd /d/coop-test/src/dinao-coop/bot
for t in test_build_hostmouse test_wall_hostmouse test_camera test_farm test_disband test_mist test_multisel test_workers_msg test_play025; do
  echo "== $t: $(timeout 600 python -u -W ignore $t.py 2>&1 | grep -E 'PASS|FAIL|UNCLEAR|^\{' | tail -3 | tr '\n' ' ')"
done
echo "== test_buildings024: $(BAR=113 timeout 900 python -u -W ignore test_buildings024.py 2>&1 | tail -2 | tr '\n' ' ')"
echo "== test_misc025: $(timeout 600 python -u -W ignore test_misc025.py 2>&1 | tail -1)"
