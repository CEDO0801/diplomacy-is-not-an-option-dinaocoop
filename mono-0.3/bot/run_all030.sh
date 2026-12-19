#!/bin/sh
# 0.3.0: campaign probes (join crash, waves, choices, host skip, progress), then the full 0.2.10 suite
cd /d/coop-test/src/dinao-coop/bot
r() { echo "== $*: $(timeout 900 python -u -W ignore "$@" 2>&1 | grep -E 'PASS|FAIL|CRASH|Error|^\{' | tail -2 | tr '\n' ' ' | cut -c1-700)"; }
r join_crash.py -726675576 1 90; r join_crash.py 2062769835 1 90
r wave_probe.py; r choice_probe.py; r cutskip_probe.py; r progress_probe.py; r test_citizentag.py
sh run_all0210.sh
