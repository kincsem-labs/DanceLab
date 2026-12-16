#!/bin/bash
# Sequential delivery captures: full show, static camera, authored placement,
# GUI hidden, position log on. One wine container at a time.
set -u
cd /home/ebarleb/Bots/DanceLab
export DANCE_GAME_DATA=/home/ebarleb/Umamusume/umamusume_Data/Persistent
export DANCE_PLACEMENT=authored
export DANCE_CAM=dynamic
export DANCE_HIDE_GUI=1
export DANCE_CAP_FPS=30
export DANCE_SHOT_INTERVAL=1000
run() {
  local song=$1 caplen=$2
  export DANCE_ROUTINE_ID="${song}_1st"
  export DANCE_CAP_LEN="$caplen"
  export DANCE_POS_LOG="Z:\\logs\\place_deliver_${song}.log"
  echo "=== START ${song} $(date -Is) ==="
  bash scripts/dance_wine_run.sh "deliver_${song}" 600 4800 official 0 0
  echo "=== DONE ${song} $(date -Is) ==="
  grep -m1 'captime done' "wine_logs/player_deliver_${song}.log" 2>/dev/null
  grep -m1 'startup' "wine_logs/player_deliver_${song}.log" 2>/dev/null
}
run 1004 126.61
run 1048 137.92
run 1081 126.01
run 1083 147.26
echo ALL_CAPTURES_DONE
