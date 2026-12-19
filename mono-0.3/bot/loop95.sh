#!/bin/sh
# usage: loop95.sh <label> <n>   (env passes through); counts guest crashes of repro_95_hostq.py
cd /d/coop-test/src/dinao-coop/bot
B="/c/Users/$USERNAME/AppData/Local/Temp/Door 407/DiplomacyIsNotAnOptionQA-B/Crashes"
P="/c/Users/$USERNAME/AppData/LocalLow/Door 407/DiplomacyIsNotAnOptionQA-B/Player.log"
for i in $(seq 1 $2); do
  n=$(ls "$B" | wc -l)
  timeout 300 python -W ignore repro_95_hostq.py >/dev/null 2>&1
  m=$(ls "$B" | wc -l)
  echo "$1 run $i: crashed=$((m-n))"
  for f in raylog rayadd dinao_coop; do cp /d/coop-test/dinao/B/BepInEx/$f.* /d/coop-test/dinao/logs/$1_${i}_$f.txt 2>/dev/null; done
  [ -f "$P" ] && cp "$P" /d/coop-test/dinao/logs/$1_${i}_player.txt
done
