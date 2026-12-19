#!/bin/sh
cd /d/coop-test/src/dinao-coop/bot
for t in test_join test_resume netlist_probe test_rmark coop_page_probe; do
  [ -f $t.py ] || { echo "== $t missing"; continue; }
  r=$(timeout 1500 python -u $t.py 2>&1 | tail -30)
  echo "== $t: $(echo "$r" | grep -E '^(PASS|FAIL)|[0-9]+/[0-9]+' | tail -1)"
  echo "$r" | grep -E "FAIL" | head -3
done
grep -h "join refused\|DINAO Coop 0" /d/coop-test/dinao/A/BepInEx/dinao_coop.log /d/coop-test/dinao/B/BepInEx/dinao_coop.log | head -4
powershell -NoProfile -ExecutionPolicy Bypass -File "D:\coop-test\dinao\stop-tests.ps1" >/dev/null 2>&1
echo "== done"
