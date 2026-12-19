#!/bin/sh
# 0.3.1: playtest 0.3.0 fixes (alt drag, branch link, cutscene pause, campaign flow, win wait, build sound, auto repair,
# control groups, fog-hidden enemies), then the full 0.3.0 suite
cd /d/coop-test/src/dinao-coop/bot
r() { echo "== $*: $(timeout 1200 python -u -W ignore "$@" 2>&1 | grep -E 'PASS|FAIL|CRASH|Error|^\{' | tail -2 | tr '\n' ' ' | cut -c1-700)"; }
r test_altdrag.py; r branchlink_probe.py; r cutpause_probe.py; r campmap_probe.py only; r campmap_probe.py start
r winwait_probe.py; r buildsound_wall_probe.py sound; r autorepair_probe.py; r squad_probe.py; r fogvis_probe.py
sh run_all030.sh
